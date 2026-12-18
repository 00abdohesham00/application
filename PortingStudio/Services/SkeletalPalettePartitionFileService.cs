using System.Text.Json;

namespace PortingStudio.Services;

public sealed record SkeletalPalettePartitionDocument(
    string Schema,
    string SourceFileName,
    SkeletalPalettePartitionResult Partition);

/// <summary>Safely persists a bounded skeletal palette partition report and payload.</summary>
public sealed class SkeletalPalettePartitionFileService
{
    public const string CurrentSchema = "PortingStudio.SkeletalPalettePartition.v1";
    public const long MaximumFileBytes = 256L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        IncludeFields = true
    };

    public void Save(
        string path,
        string sourceFileName,
        SkeletalPalettePartitionResult partition,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFileName);
        ArgumentNullException.ThrowIfNull(partition);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("Skeletal palette output directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(directory, "Skeletal palette output directory");
        if (File.Exists(fullPath))
            FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal palette output file");

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            new SkeletalPalettePartitionDocument(CurrentSchema, sourceFileName, partition), Options);
        if (payload.Length == 0 || payload.LongLength > MaximumFileBytes)
            throw new InvalidDataException($"Skeletal palette output exceeds {MaximumFileBytes / (1024 * 1024)} MiB.");

        string temporary = Path.Combine(directory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                stream.Write(payload);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
