using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record Ps4PkgSourceIntakeDocument(
    string Schema,
    DateTimeOffset CreatedUtc,
    Ps4PkgSourceIntakeReport Report);

/// <summary>Atomic JSON persistence and source revalidation for PKG intake inventories.</summary>
public sealed class Ps4PkgSourceIntakeReportFileService
{
    public const string Schema = "ps4-pkg-source-intake.v1";
    public const long MaximumReportBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64,
        WriteIndented = true
    };

    public void WriteAtomic(
        string reportPath,
        Ps4PkgSourceIntakeReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(report);
        cancellationToken.ThrowIfCancellationRequested();

        string destination = Path.GetFullPath(reportPath);
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("The PKG intake report parent directory must already exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "PKG intake report parent");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("The PKG intake report destination already exists; choose a new filename.");

        var document = new Ps4PkgSourceIntakeDocument(Schema, DateTimeOffset.UtcNow, report);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        if (bytes.Length > MaximumReportBytes)
            throw new InvalidDataException($"PKG intake report exceeds the {MaximumReportBytes:N0}-byte size limit.");

        string temporary = Path.Combine(parent, ".PortingStudio-PkgIntake-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            FileSystemPathSafety.RejectReparsePoints(temporary, "Staged PKG intake report");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public Ps4PkgSourceIntakeDocument Read(
        string reportPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(reportPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("PKG source intake report was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PKG source intake report");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > MaximumReportBytes)
            throw new InvalidDataException($"PKG intake report must be between 1 and {MaximumReportBytes:N0} bytes.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        cancellationToken.ThrowIfCancellationRequested();

        using JsonDocument json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        RejectDuplicateProperties(json.RootElement);
        Ps4PkgSourceIntakeDocument? document = JsonSerializer.Deserialize<Ps4PkgSourceIntakeDocument>(bytes, Options);
        if (document is null || !string.Equals(document.Schema, Schema, StringComparison.Ordinal) ||
            document.Report is null || document.Report.Header is null ||
            document.Report.Entries is null || document.Report.Warnings is null ||
            document.Report.Limitations is null || document.Report.EntryFamilies is null)
            throw new InvalidDataException($"PKG intake report does not match schema '{Schema}'.");
        if (document.Report.Entries.Count > 100_000 || document.Report.Warnings.Count > 100_000 ||
            document.Report.Limitations.Count > 128 || document.Report.EntryFamilies.Count > 4096)
            throw new InvalidDataException("PKG intake report exceeds one or more structural limits.");
        return document;
    }

    public Ps4PkgSourceIntakeReport VerifyAgainstPackage(
        string reportPath,
        string pkgPath,
        CancellationToken cancellationToken = default)
    {
        Ps4PkgSourceIntakeDocument saved = Read(reportPath, cancellationToken);
        Ps4PkgSourceIntakeReport current =
            new Ps4PkgSourceIntakeService().Inspect(pkgPath, cancellationToken);
        byte[] savedBytes = JsonSerializer.SerializeToUtf8Bytes(saved.Report, Options);
        byte[] currentBytes = JsonSerializer.SerializeToUtf8Bytes(current, Options);
        if (!savedBytes.AsSpan().SequenceEqual(currentBytes))
            throw new InvalidDataException("Saved PKG intake inventory does not match the selected source package's current metadata.");
        return current;
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Duplicate JSON property '{property.Name}' in PKG intake report.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item);
        }
    }
}
