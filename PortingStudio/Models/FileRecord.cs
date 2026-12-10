namespace PortingStudio.Models;

public sealed record FileRecord(
    string RelativePath,
    string Extension,
    long SizeBytes,
    string Category);
