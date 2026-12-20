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
    IReadOnlyList<string> Issues,
    int SkeletalInterchangesChecked = 0,
    int SkeletalPalettePartitionsChecked = 0,
    int SkinnedVertexStreamPackagesChecked = 0,
    int SkeletalMaterialBindingsChecked = 0);

/// <summary>
/// Writes portable semantic-validation reports. Package-local reports are only
/// allowed before the package hash manifest; later exports must be outside the
/// package so they cannot invalidate its integrity inventory.
/// </summary>
public sealed class PreparedPackageSemanticValidationReportExporter
{
    public const string ReportFileName = "portingstudio-semantic-validation.json";
    private const string PackageManifestFileName = "portingstudio-package-manifest.json";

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

        string manifest = Path.Combine(root, PackageManifestFileName);
        if (File.Exists(manifest) || Directory.Exists(manifest))
            throw new InvalidOperationException(
                "The package integrity manifest already exists. Export the semantic report outside the package to preserve its file inventory.");

        return WriteCore(Path.Combine(root, ReportFileName), root, result, cancellationToken);
    }

    public string WriteToFile(
        string destinationPath,
        string packageRoot,
        PreparedPackageSemanticValidationResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageRoot);
        string destination = Path.GetFullPath(destinationPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        if (IsWithin(root, destination))
            throw new InvalidOperationException(
                "Standalone semantic reports must be saved outside the prepared package so its integrity manifest remains valid.");

        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("The selected report destination folder does not exist.");
        EnsureNoReparsePointInPath(root);
        EnsureNoReparsePointInPath(parent);

        return WriteCore(destination, root, result, cancellationToken);
    }

    private static string WriteCore(
        string destination,
        string root,
        PreparedPackageSemanticValidationResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException($"Refusing to overwrite existing semantic validation report: {destination}");

        string parent = Path.GetDirectoryName(destination)!;
        string temporary = Path.Combine(parent,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var report = new PreparedPackageSemanticValidationReport(
            SchemaVersion: 4,
            GeneratedAtUtc: DateTime.UtcNow,
            PackageDirectory: Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            IsValid: result.IsValid,
            ObjFilesChecked: result.ObjFilesChecked,
            MaterialLibrariesChecked: result.MaterialLibrariesChecked,
            ReferencesChecked: result.ReferencesChecked,
            Issues: result.Issues.ToArray(),
            SkeletalInterchangesChecked: result.SkeletalInterchangesChecked,
            SkeletalPalettePartitionsChecked: result.SkeletalPalettePartitionsChecked,
            SkinnedVertexStreamPackagesChecked: result.SkinnedVertexStreamPackagesChecked,
            SkeletalMaterialBindingsChecked: result.SkeletalMaterialBindingsChecked);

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

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative == "." ||
            (!Path.IsPathRooted(relative) &&
             relative != ".." &&
             !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
             !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
