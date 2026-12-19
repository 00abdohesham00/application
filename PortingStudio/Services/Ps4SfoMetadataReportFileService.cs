using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Ps4SfoMetadataExportReport(
    int SchemaVersion,
    string SourceFileName,
    long SourceLength,
    string SourceSha256,
    uint SfoVersion,
    int EntryCount,
    IReadOnlyList<Ps4SfoEntry> Entries,
    Ps4TitleMetadata Metadata,
    IReadOnlyList<string> ParserWarnings,
    string Scope);

/// <summary>
/// Exports a bounded, read-only PARAM.SFO inspection as a standalone JSON report.
/// The source fingerprint identifies the exact SFO bytes inspected; no PKG
/// decryption or game-content extraction is performed.
/// </summary>
public sealed class Ps4SfoMetadataReportFileService
{
    public const int MaximumReportBytes = 64 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public Ps4SfoMetadataExportReport Export(
        string sourceSfoPath,
        string reportPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSfoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourceSfoPath);
        string output = Path.GetFullPath(reportPath);
        if (string.Equals(source, output, PathComparison()))
            throw new InvalidDataException("PARAM.SFO metadata report cannot overwrite its source file.");
        if (!File.Exists(source))
            throw new FileNotFoundException("PARAM.SFO source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PARAM.SFO source");

        string? parent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("PARAM.SFO report destination folder does not exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "PARAM.SFO report destination");
        if (File.Exists(output))
            FileSystemPathSafety.RejectReparsePoints(output, "PARAM.SFO report destination");

        Ps4SfoReport inspected;
        long sourceLength;
        byte[] sourceHash;
        using (var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan))
        {
            sourceLength = stream.Length;
            if (sourceLength is < 20 or > 16 * 1024 * 1024)
                throw new InvalidDataException("PARAM.SFO source size is outside the 20-byte to 16-MiB inspection limit.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            sourceHash = hash.GetHashAndReset();
            cancellationToken.ThrowIfCancellationRequested();

            // Keep the read-only source handle open while the parser reopens it.
            // FileShare.Read prevents a new writer from changing the source
            // between fingerprinting and parsing.
            inspected = new Ps4SfoInspector().Inspect(source, cancellationToken);
            if (stream.Length != sourceLength)
                throw new IOException("PARAM.SFO source length changed during report generation.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var report = new Ps4SfoMetadataExportReport(
            1,
            Path.GetFileName(source),
            sourceLength,
            Convert.ToHexString(sourceHash),
            inspected.Version,
            inspected.EntryCount,
            inspected.Entries,
            inspected.Metadata,
            inspected.Warnings,
            "Read-only PARAM.SFO metadata interpretation. No PKG decryption or game-content extraction is performed.");

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions);
        if (bytes.Length is <= 0 or > MaximumReportBytes)
            throw new InvalidDataException("PARAM.SFO JSON report exceeds the 64-MiB export limit.");

        string temporary = Path.Combine(parent,
            "." + Path.GetFileName(output) + "." + Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var destination = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.WriteThrough))
            {
                destination.Write(bytes);
                destination.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, output, overwrite: true);
            return report;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { /* Preserve the original export or publication error. */ }
        }
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;


    public Ps4SfoMetadataExportReport Read(
        string reportPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(reportPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("PARAM.SFO metadata report was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PARAM.SFO metadata report");

        byte[] bytes;
        using (var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan))
        {
            if (stream.Length is <= 0 or > MaximumReportBytes)
                throw new InvalidDataException("PARAM.SFO metadata report size is outside the 64-MiB reader limit.");
            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("PARAM.SFO metadata report grew beyond its inspected size.");
        }

        using JsonDocument document = JsonDocument.Parse(bytes,
            new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
        ValidateNoDuplicateProperties(document.RootElement);
        Ps4SfoMetadataExportReport? report =
            JsonSerializer.Deserialize<Ps4SfoMetadataExportReport>(bytes, JsonOptions);
        if (report is null)
            throw new InvalidDataException("PARAM.SFO metadata report could not be deserialized.");
        ValidateModel(report);
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    public Ps4SfoMetadataExportReport VerifyAgainstSource(
        string reportPath,
        string sourceSfoPath,
        CancellationToken cancellationToken = default)
    {
        Ps4SfoMetadataExportReport saved = Read(reportPath, cancellationToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSfoPath);
        string source = Path.GetFullPath(sourceSfoPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("PARAM.SFO source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PARAM.SFO source");

        Ps4SfoReport inspected;
        long sourceLength;
        byte[] sourceHash;
        using (var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan))
        {
            sourceLength = stream.Length;
            if (sourceLength is < 20 or > 16 * 1024 * 1024)
                throw new InvalidDataException("PARAM.SFO source size is outside the 20-byte to 16-MiB inspection limit.");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[BufferSize];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            sourceHash = hash.GetHashAndReset();
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.Equals(saved.SourceFileName, Path.GetFileName(source), StringComparison.Ordinal) ||
                saved.SourceLength != sourceLength ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(saved.SourceSha256), sourceHash))
                throw new InvalidDataException("PARAM.SFO source filename, length or SHA-256 does not match the saved report.");

            inspected = new Ps4SfoInspector().Inspect(source, cancellationToken);
            if (stream.Length != sourceLength)
                throw new IOException("PARAM.SFO source length changed during report verification.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (saved.SfoVersion != inspected.Version ||
            saved.EntryCount != inspected.EntryCount ||
            !saved.Entries.SequenceEqual(inspected.Entries) ||
            !saved.ParserWarnings.SequenceEqual(inspected.Warnings, StringComparer.Ordinal) ||
            !JsonSerializer.SerializeToUtf8Bytes(saved.Metadata, JsonOptions).AsSpan().SequenceEqual(
                JsonSerializer.SerializeToUtf8Bytes(inspected.Metadata, JsonOptions)))
            throw new InvalidDataException("PARAM.SFO report metadata or parsed entries do not match the selected source.");

        return saved;
    }

    private static void ValidateModel(Ps4SfoMetadataExportReport report)
    {
        if (report.SchemaVersion != 1 ||
            string.IsNullOrWhiteSpace(report.SourceFileName) ||
            Path.GetFileName(report.SourceFileName) != report.SourceFileName ||
            report.SourceFileName.Length > 260 || report.SourceFileName.Any(char.IsControl) ||
            report.SourceLength is < 20 or > 16 * 1024 * 1024 ||
            report.SourceSha256 is null || report.SourceSha256.Length != 64 ||
            !report.SourceSha256.All(Uri.IsHexDigit) ||
            report.EntryCount is < 0 or > 4096 ||
            report.Entries is null || report.Entries.Count != report.EntryCount ||
            report.Entries.Any(entry => entry is null ||
                string.IsNullOrWhiteSpace(entry.Key) || entry.Key.Length > 4096 ||
                entry.Key.Any(char.IsControl) || entry.Length > 1024 * 1024 ||
                entry.MaximumLength < entry.Length || string.IsNullOrWhiteSpace(entry.Type) ||
                entry.Type.Length > 32 || entry.Value is null || entry.Value.Length > 2 * 1024 * 1024) ||
            report.Metadata is null || report.Metadata.LocalizedTitles is null ||
            report.Metadata.Notes is null || report.Metadata.LocalizedTitles.Count > 4096 ||
            report.Metadata.Notes.Count > 4096 ||
            report.ParserWarnings is null || report.ParserWarnings.Count > 4096 ||
            report.ParserWarnings.Any(warning => warning is null || warning.Length > 4096) ||
            report.Scope != "Read-only PARAM.SFO metadata interpretation. No PKG decryption or game-content extraction is performed.")
            throw new InvalidDataException("PARAM.SFO metadata report schema or summary fields are invalid.");
    }

    private static void ValidateNoDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"PARAM.SFO report contains duplicate JSON property '{property.Name}'.");
                ValidateNoDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                ValidateNoDuplicateProperties(item);
        }
    }

}
