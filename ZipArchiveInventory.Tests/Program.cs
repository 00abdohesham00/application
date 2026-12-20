using System.IO.Compression;
using System.Security.Cryptography;
using PortingStudio.Services;

string root = Path.Combine(Path.GetTempPath(), "PortingStudioZipInventory_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int passed = 0, failed = 0;
try
{
    string safePath = Path.Combine(root, "safe.zip");
    using (var stream = File.Create(safePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(zip.CreateEntry("textures/albedo.dds").Open())) writer.Write("fixture");
        zip.CreateEntry("models/hero.glb");
        zip.CreateEntry("textures/console.xpr2");
        zip.CreateEntry("models/");
        using (var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open())) writer.Write("metadata only");
    }
    var safe = new ZipArchiveInventoryService().Inspect(safePath);
    Check("Inventories ordinary ZIP files and directories without extraction", safe.EntryCount == 5 && safe.FileCount == 4 && safe.DirectoryCount == 1 && safe.IsSafeToExtractAsListed &&
        safe.AssetCandidates.Count == 4 && safe.AssetCandidates.Any(item => item.AssetFamily == "Texture") &&
        safe.AssetCandidates.Any(item => item.AssetFamily == "Texture / Console package candidate") &&
        safe.AssetCandidates.Any(item => item.AssetFamily == "Geometry / Model"));


    string inventoryReportPath = Path.Combine(root, "safe-inventory.json");
    var inventoryFiles = new ZipArchiveInventoryReportFileService();
    inventoryFiles.WriteAtomic(inventoryReportPath, safePath, safe);
    var reopenedInventory = inventoryFiles.Read(inventoryReportPath);
    Check("Persists ZIP inventory as strict JSON with a source SHA-256", reopenedInventory.Report.EntryCount == safe.EntryCount && reopenedInventory.ArchiveSha256.Length == 64);
    bool staleInventoryRejected = false;
    try { inventoryFiles.WriteAtomic(Path.Combine(root, "stale-inventory.json"), safePath, safe with { FileCount = safe.FileCount + 1 }); }
    catch (InvalidDataException) { staleInventoryRejected = true; }
    Check("Refuses to persist an inventory object that no longer matches the source archive", staleInventoryRejected);

    var verifiedInventory = inventoryFiles.VerifyAgainstArchive(inventoryReportPath, safePath);
    Check("Revalidates a saved ZIP inventory against the unchanged source archive", verifiedInventory.EntryCount == safe.EntryCount);
    string candidateExportPath = Path.Combine(root, "candidate-export");
    string sourceHashBeforeExport = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(safePath)));
    var exportManifest = new ZipArchiveCandidateExportService().ExportCandidates(safePath, candidateExportPath);
    string exportedGlbPath = Path.Combine(candidateExportPath, "models", "hero.glb");
    string exportedGlbHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exportedGlbPath)));
    Check("Exports inventoried candidate bytes into a new staged directory with per-file SHA-256 evidence",
        exportManifest.ExportedFileCount == safe.AssetCandidates.Count &&
        File.ReadAllText(Path.Combine(candidateExportPath, "textures", "albedo.dds")) == "fixture" &&
        exportManifest.Files.Any(item => item.ArchivePath == "models/hero.glb" && item.Sha256 == exportedGlbHash) &&
        File.Exists(Path.Combine(candidateExportPath, "candidate-export-manifest.json")) &&
        exportManifest.SourceArchiveSha256 == sourceHashBeforeExport &&
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(safePath))) == sourceHashBeforeExport);

    var exportService = new ZipArchiveCandidateExportService();
    var verifiedExport = exportService.VerifyExport(candidateExportPath, safePath);
    Check("Verifies candidate export source provenance and every listed output hash", verifiedExport.ExportedFileCount == exportManifest.ExportedFileCount);
    string tamperTarget = Path.Combine(candidateExportPath, "textures", "albedo.dds");
    File.WriteAllText(tamperTarget, "tampered");
    bool tamperedCandidateRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { tamperedCandidateRejected = true; }
    File.WriteAllText(tamperTarget, "fixture");
    Check("Rejects candidate export files whose bytes no longer match the manifest SHA-256", tamperedCandidateRejected);
    string unlistedPath = Path.Combine(candidateExportPath, "unlisted.bin");
    File.WriteAllText(unlistedPath, "unexpected");
    bool unlistedCandidateRejected = false;
    try { _ = exportService.VerifyExport(candidateExportPath, safePath); }
    catch (InvalidDataException) { unlistedCandidateRejected = true; }
    File.Delete(unlistedPath);
    Check("Rejects unlisted files added to a candidate export directory", unlistedCandidateRejected);
    bool existingExportRejected = false;
    try { _ = new ZipArchiveCandidateExportService().ExportCandidates(safePath, candidateExportPath); }
    catch (IOException) { existingExportRejected = true; }
    Check("Refuses to merge with or overwrite an existing candidate export directory", existingExportRejected);
    bool hostileExportRejected = false;
    try { _ = new ZipArchiveCandidateExportService().ExportCandidates(hostilePath, Path.Combine(root, "hostile-export")); }
    catch (InvalidDataException) { hostileExportRejected = true; }
    Check("Blocks candidate export from archives with unsafe paths or duplicate targets", hostileExportRejected);


    string modifiedArchivePath = Path.Combine(root, "modified.zip");
    File.Copy(safePath, modifiedArchivePath);
    using (var stream = new FileStream(modifiedArchivePath, FileMode.Append, FileAccess.Write)) stream.WriteByte(0x42);
    bool changedArchiveRejected = false;
    try { _ = inventoryFiles.VerifyAgainstArchive(inventoryReportPath, modifiedArchivePath); }
    catch (InvalidDataException) { changedArchiveRejected = true; }
    Check("Rejects a saved inventory when the source archive fingerprint changes", changedArchiveRejected);

    string duplicateJsonPath = Path.Combine(root, "duplicate-inventory-property.json");
    string inventoryJson = File.ReadAllText(inventoryReportPath);
    File.WriteAllText(duplicateJsonPath, inventoryJson.Replace("\"schema\":", "\"schema\":\"tampered\",\"schema\":", StringComparison.Ordinal));
    bool duplicateJsonRejected = false;
    try { _ = inventoryFiles.Read(duplicateJsonPath); }
    catch (InvalidDataException) { duplicateJsonRejected = true; }
    Check("Rejects duplicate JSON properties in saved ZIP inventories", duplicateJsonRejected);

    string hostilePath = Path.Combine(root, "hostile.zip");
    using (var stream = File.Create(hostilePath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("../escape.txt");
        zip.CreateEntry("/rooted.txt");
        zip.CreateEntry("safe/item.bin");
        zip.CreateEntry("safe/item.bin");
        zip.CreateEntry("CON.txt");
        zip.CreateEntry("trailing-dot.");
        zip.CreateEntry("trailing-space ");
        zip.CreateEntry("bad<name>.dds");
        var link = zip.CreateEntry("link");
        link.ExternalAttributes = unchecked((int)0xA1FF0000);
    }
    var hostile = new ZipArchiveInventoryService().Inspect(hostilePath);
    Check("Flags traversal, rooted paths, duplicate targets, and Unix symbolic links",
        hostile.UnsafePathCount == 6 && hostile.DuplicatePathCount == 1 && hostile.SymbolicLinkCount == 1 && !hostile.IsSafeToExtractAsListed);

    string conflictPath = Path.Combine(root, "conflict.zip");
    using (var stream = File.Create(conflictPath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("assets");
        zip.CreateEntry("assets/texture.dds");
    }
    var conflict = new ZipArchiveInventoryService().Inspect(conflictPath);
    Check("Rejects file-versus-directory path conflicts", conflict.PathConflictCount == 1 && !conflict.IsSafeToExtractAsListed);

    string reverseConflictPath = Path.Combine(root, "reverse-conflict.zip");
    using (var stream = File.Create(reverseConflictPath))
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
    {
        zip.CreateEntry("assets/texture.dds");
        zip.CreateEntry("assets");
    }
    var reverseConflict = new ZipArchiveInventoryService().Inspect(reverseConflictPath);
    Check("Rejects reverse-ordered file-versus-directory path conflicts", reverseConflict.PathConflictCount == 1 && !reverseConflict.IsSafeToExtractAsListed);

    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    bool cancellationObserved = false;
    try { new ZipArchiveInventoryService().Inspect(safePath, cancelled.Token); }
    catch (OperationCanceledException) { cancellationObserved = true; }
    Check("Honors cancellation before opening an archive", cancellationObserved);
}
finally { Directory.Delete(root, recursive: true); }

void Check(string name, bool condition)
{
    if (condition) { passed++; Console.WriteLine("PASS " + name); }
    else { failed++; Console.WriteLine("FAIL " + name); }
}
Console.WriteLine($"ZIP archive inventory: {passed} passed, {failed} failed.");
if (failed != 0) Environment.Exit(1);
