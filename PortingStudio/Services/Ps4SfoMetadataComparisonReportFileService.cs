using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Services;

public sealed record Ps4SfoMetadataComparisonExportReport(
    int SchemaVersion, DateTimeOffset CreatedUtc,
    Ps4SfoMetadataComparisonReport Comparison, string Scope);

/// <summary>Persists bounded PARAM.SFO comparison results without authenticating their source reports.</summary>
public sealed class Ps4SfoMetadataComparisonReportFileService
{
    public const int MaximumReportBytes = 16 * 1024 * 1024;
    private const string ScopeText =
        "Comparison of two saved PARAM.SFO metadata reports. Verify each source report separately when provenance is required.";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public Ps4SfoMetadataComparisonExportReport Write(
        string reportPath, Ps4SfoMetadataComparisonReport comparison,
        bool overwriteExisting = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(comparison);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateComparison(comparison);
        string destination = Path.GetFullPath(reportPath);
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("SFO comparison report destination folder does not exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "SFO comparison report destination");
        if (File.Exists(destination))
        {
            FileSystemPathSafety.RejectReparsePoints(destination, "SFO comparison report destination");
            if (!overwriteExisting)
                throw new IOException("SFO comparison report already exists; overwrite was not authorized.");
        }
        if (Directory.Exists(destination))
            throw new IOException("SFO comparison report destination is a directory.");

        var report = new Ps4SfoMetadataComparisonExportReport(1, DateTimeOffset.UtcNow, comparison, ScopeText);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, Options);
        if (bytes.Length is <= 0 or > MaximumReportBytes)
            throw new InvalidDataException("SFO comparison report exceeds the 16-MiB size limit.");
        string temporary = Path.Combine(parent,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            _ = Read(temporary, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: overwriteExisting);
            return report;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { /* Preserve the original publication error. */ }
        }
    }

    public Ps4SfoMetadataComparisonExportReport Read(
        string reportPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(reportPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("SFO comparison report was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "SFO comparison report");
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan))
        {
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("SFO comparison report size is outside the 16-MiB reader limit.");
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new IOException("SFO comparison report grew beyond its inspected size.");
        }
        using JsonDocument document = JsonDocument.Parse(bytes,
            new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        RejectDuplicateProperties(document.RootElement, cancellationToken);
        Ps4SfoMetadataComparisonExportReport? report =
            JsonSerializer.Deserialize<Ps4SfoMetadataComparisonExportReport>(bytes, Options);
        if (report is null || report.SchemaVersion != 1 || report.CreatedUtc == default ||
            report.Scope != ScopeText || report.Comparison is null)
            throw new InvalidDataException("SFO comparison report schema or summary fields are invalid.");
        ValidateComparison(report.Comparison);
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    private static void ValidateComparison(Ps4SfoMetadataComparisonReport comparison)
    {
        static bool ValidName(string? value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= 260 &&
            Path.GetFileName(value) == value && !value.Any(char.IsControl);
        static bool ValidHash(string? value) =>
            value is { Length: 64 } && value.All(Uri.IsHexDigit);
        if (!ValidName(comparison.BeforeSourceFileName) || !ValidName(comparison.AfterSourceFileName) ||
            !ValidHash(comparison.BeforeSourceSha256) || !ValidHash(comparison.AfterSourceSha256) ||
            comparison.FieldChanges is null || comparison.EntryChanges is null ||
            comparison.FieldChanges.Count > 8192 || comparison.EntryChanges.Count > 4096 ||
            comparison.EntriesUnchanged < 0 || comparison.EntriesChanged < 0 ||
            comparison.EntriesAdded < 0 || comparison.EntriesRemoved < 0 || comparison.EntriesAmbiguous < 0 ||
            (long)comparison.EntriesUnchanged + comparison.EntriesChanged + comparison.EntriesAdded +
            comparison.EntriesRemoved + comparison.EntriesAmbiguous != comparison.EntryChanges.Count)
            throw new InvalidDataException("SFO comparison report contains invalid counts or source identity fields.");
        foreach (Ps4SfoMetadataFieldChange field in comparison.FieldChanges)
            if (field is null || string.IsNullOrWhiteSpace(field.Field) || field.Field.Length > 512 ||
                field.Before is null || field.After is null || field.Before.Length > 8192 || field.After.Length > 8192)
                throw new InvalidDataException("SFO comparison report contains an invalid metadata field change.");
        foreach (Ps4SfoEntryChange entry in comparison.EntryChanges)
            if (entry is null || string.IsNullOrWhiteSpace(entry.Key) || entry.Key.Length > 4096 ||
                entry.Change is not ("Unchanged" or "Changed" or "Added" or "Removed" or "Ambiguous") ||
                entry.Before is null || entry.After is null || entry.Before.Count > 4096 || entry.After.Count > 4096 ||
                entry.Before.Any(item => item is null || item.Key != entry.Key) ||
                entry.After.Any(item => item is null || item.Key != entry.Key))
                throw new InvalidDataException("SFO comparison report contains an invalid raw-entry change.");
    }

    private static void RejectDuplicateProperties(JsonElement element, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"SFO comparison report contains duplicate or case-variant property '{property.Name}'.");
                RejectDuplicateProperties(property.Value, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, cancellationToken);
    }
}
