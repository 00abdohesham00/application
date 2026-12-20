namespace PortingStudio.Models;

public sealed class ScanReport
{
    public required string RootPath { get; init; }
    public DateTime ScannedAtUtc { get; init; } = DateTime.UtcNow;
    public List<FileRecord> Files { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
    public long TotalBytes => Files.Sum(f => f.SizeBytes);
    public int FileCount => Files.Count;
    public int DirectoryCount { get; set; }
}
