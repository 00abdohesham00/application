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
}
