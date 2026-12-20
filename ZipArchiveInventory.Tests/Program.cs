using System.IO.Compression;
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
