using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageSemanticValidationReport(
    int SchemaVersion,
    DateTime GeneratedAtUtc,
    string PackageDirectory,
    bool IsValid,
    int ObjFilesChecked,
    int MaterialLibrariesChecked,
    int ReferencesChecked,
    IReadOnlyList<string> Issues);

/// <summary>
/// Writes a portable, machine-readable semantic validation result into a prepared package.
/// The report intentionally contains no absolute source or package paths.
/// </summary>
public sealed class PreparedPackageSemanticValidationReportExporter
{
    public const string ReportFileName = "portingstudio-semantic-validation.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string Write(
        string packageRoot,
        PreparedPackageSemanticValidationResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        EnsureNoReparsePointInPath(root);

        string destination = Path.Combine(root, ReportFileName);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException($"Refusing to overwrite existing semantic validation report: {ReportFileName}");

        string temporary = Path.Combine(root, "." + ReportFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var report = new PreparedPackageSemanticValidationReport(
            SchemaVersion: 1,
            GeneratedAtUtc: DateTime.UtcNow,
            PackageDirectory: Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            IsValid: result.IsValid,
            ObjFilesChecked: result.ObjFilesChecked,
            MaterialLibrariesChecked: result.MaterialLibrariesChecked,
            ReferencesChecked: result.ReferencesChecked,
            Issues: result.Issues.ToArray());

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 16 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, report, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
            return destination;
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void EnsureNoReparsePointInPath(string path)
    {
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    "Semantic validation report path cannot pass through a symbolic link or reparse point.");

            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, PathComparison()))
                break;
            current = parent;
        }
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
