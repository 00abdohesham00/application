using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record ZipArchiveInventoryDocument(string Schema, DateTimeOffset CreatedUtc, string ArchiveSha256, ZipArchiveInventoryReport Report);

/// <summary>Strict, atomic persistence for ZIP inventories, with source archive revalidation.</summary>
public sealed class ZipArchiveInventoryReportFileService
{
    public const string Schema = "porting-studio.zip-inventory.v1";
    public const long MaximumReportBytes = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64,
        WriteIndented = true
    };

    public void WriteAtomic(string reportPath, string archivePath, ZipArchiveInventoryReport report, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();
        string destination = Path.GetFullPath(reportPath);
        string parent = Path.GetDirectoryName(destination) ?? throw new InvalidOperationException("Report destination has no parent directory.");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("ZIP inventory report parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "ZIP inventory report parent");
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("ZIP inventory report destination already exists.");
        string archive = Path.GetFullPath(archivePath);
        FileSystemPathSafety.RejectReparsePoints(archive, "ZIP archive");
        if (!string.Equals(Path.GetFullPath(report.ArchivePath), archive, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Inventory report belongs to a different archive path.");

        // Hold a read-only sharing lock across inventory comparison and publication so another
        // process cannot replace or modify the source between fingerprinting and report creation.
        using var sourceLock = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.SequentialScan);
        string hashBefore = ComputeSha256(sourceLock, cancellationToken);
        ZipArchiveInventoryReport current = new ZipArchiveInventoryService().Inspect(archive, cancellationToken);
        byte[] suppliedInventory = JsonSerializer.SerializeToUtf8Bytes(report, Options);
        byte[] currentInventory = JsonSerializer.SerializeToUtf8Bytes(current, Options);
        if (!suppliedInventory.AsSpan().SequenceEqual(currentInventory))
            throw new InvalidDataException("The supplied ZIP inventory is stale or does not match the current source archive.");
        string hashAfter = ComputeSha256(sourceLock, cancellationToken);
        if (!string.Equals(hashBefore, hashAfter, StringComparison.Ordinal))
            throw new IOException("Source archive changed while its inventory report was being prepared.");
        var document = new ZipArchiveInventoryDocument(Schema, DateTimeOffset.UtcNow, hashAfter, report);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        if (bytes.Length == 0 || bytes.Length > MaximumReportBytes) throw new InvalidDataException("ZIP inventory report exceeds its size limit.");
        string temporary = Path.Combine(parent, ".PortingStudio-ZipInventory-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            FileSystemPathSafety.RejectReparsePoints(temporary, "Staged ZIP inventory report");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public ZipArchiveInventoryDocument Read(string reportPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(reportPath);
        if (!File.Exists(path)) throw new FileNotFoundException("ZIP inventory report was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "ZIP inventory report");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > MaximumReportBytes) throw new InvalidDataException("ZIP inventory report has an invalid size.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        using JsonDocument json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        RejectDuplicateProperties(json.RootElement);
        ZipArchiveInventoryDocument? document = JsonSerializer.Deserialize<ZipArchiveInventoryDocument>(bytes, Options);
        if (document is null || document.Schema != Schema || document.Report is null ||
            document.Report.Entries is null || document.Report.AssetCandidates is null || document.Report.Warnings is null ||
            string.IsNullOrWhiteSpace(document.ArchiveSha256) || document.ArchiveSha256.Length != 64 || !document.ArchiveSha256.All(Uri.IsHexDigit) ||
            document.Report.EntryCount != document.Report.Entries.Count ||
            document.Report.AssetCandidates.Count > document.Report.EntryCount ||
            document.Report.EntryCount > ZipArchiveInventoryService.MaximumEntries)
            throw new InvalidDataException("ZIP inventory report failed schema or structural validation.");
        return document;
    }

    public ZipArchiveInventoryReport VerifyAgainstArchive(string reportPath, string archivePath, CancellationToken cancellationToken = default)
    {
        ZipArchiveInventoryDocument saved = Read(reportPath, cancellationToken);
        string archive = Path.GetFullPath(archivePath);
        FileSystemPathSafety.RejectReparsePoints(archive, "ZIP archive");
        string currentHash = ComputeSha256(archive, cancellationToken);
        if (!string.Equals(saved.ArchiveSha256, currentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ZIP inventory report does not match the selected archive's current SHA-256 fingerprint.");
        ZipArchiveInventoryReport current = new ZipArchiveInventoryService().Inspect(archive, cancellationToken);
        byte[] savedReport = JsonSerializer.SerializeToUtf8Bytes(saved.Report, Options);
        byte[] currentReport = JsonSerializer.SerializeToUtf8Bytes(current, Options);
        if (!savedReport.AsSpan().SequenceEqual(currentReport))
            throw new InvalidDataException("ZIP inventory report differs from the current archive inventory.");
        return current;
    }

    private static string ComputeSha256(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return ComputeSha256(stream, cancellationToken);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException($"Duplicate JSON property '{property.Name}' in ZIP inventory report.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }
}
