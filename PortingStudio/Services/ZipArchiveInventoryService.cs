using System.IO.Compression;

namespace PortingStudio.Services;

public sealed record ZipArchiveInventoryEntry(string OriginalPath, string NormalizedPath, long CompressedBytes, long UncompressedBytes, bool IsDirectory, bool IsSymbolicLink, bool IsPathSafe, bool IsDuplicatePath, string Assessment);
public sealed record ZipArchiveAssetCandidate(string ArchivePath, string Extension, string AssetFamily, long DeclaredBytes, string Evidence);
public sealed record ZipArchiveInventoryReport(string ArchivePath, long ArchiveBytes, int EntryCount, int FileCount, int DirectoryCount, long DeclaredUncompressedBytes, int UnsafePathCount, int SymbolicLinkCount, int DuplicatePathCount, int PathConflictCount, int HighExpansionRatioCount, IReadOnlyList<ZipArchiveInventoryEntry> Entries, IReadOnlyList<ZipArchiveAssetCandidate> AssetCandidates, IReadOnlyList<string> Warnings)
{
    public bool IsSafeToExtractAsListed => UnsafePathCount == 0 && SymbolicLinkCount == 0 && DuplicatePathCount == 0 && PathConflictCount == 0 && HighExpansionRatioCount == 0 && Warnings.Count == 0;
}

/// <summary>Read-only ZIP central-directory inventory. Entry payloads are never opened, decompressed, or extracted.</summary>
public sealed class ZipArchiveInventoryService
{
    public const int MaximumEntries = 100_000;
    public const long MaximumArchiveBytes = 8L * 1024 * 1024 * 1024;
    public const long MaximumEntryUncompressedBytes = 512L * 1024 * 1024;
    public const long MaximumTotalUncompressedBytes = 8L * 1024 * 1024 * 1024;
    public const double MaximumExpansionRatio = 1_000d;

    public ZipArchiveInventoryReport Inspect(string archivePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(archivePath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("ZIP archive was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "ZIP archive");
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        long archiveBytes = stream.Length;
        if (archiveBytes <= 0 || archiveBytes > MaximumArchiveBytes)
            throw new InvalidDataException($"ZIP archive size must be between 1 byte and {MaximumArchiveBytes:N0} bytes.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count > MaximumEntries)
            throw new InvalidDataException($"ZIP archive exceeds the {MaximumEntries:N0}-entry inspection limit.");

        var entries = new List<ZipArchiveInventoryEntry>(archive.Entries.Count);
        var assetCandidates = new List<ZipArchiveAssetCandidate>();
        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pathKinds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        int pathConflicts = 0;
        long totalUncompressed = 0;
        int files = 0, directories = 0, unsafePaths = 0, symlinks = 0, duplicates = 0, highRatios = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string original = entry.FullName;
            bool isDirectory = original.EndsWith("/", StringComparison.Ordinal) || original.EndsWith("\\", StringComparison.Ordinal);
            bool isSymlink = IsUnixSymbolicLink(entry.ExternalAttributes);
            string normalized = original.Replace('\\', '/');
            string collisionKey = normalized.TrimEnd('/');
            bool safe = IsSafeRelativePath(normalized, out string issue);
            bool duplicate = safe && !seen.Add(collisionKey);
            string assessment = "Central-directory metadata only; entry payload was not opened or extracted.";
            if (!safe) { unsafePaths++; assessment = issue; }
            if (isSymlink) { symlinks++; assessment += " Unix symbolic-link entry; do not follow or extract as a regular file."; }
            if (duplicate) { duplicates++; assessment += " Duplicate path under case-insensitive comparison; extraction target would be ambiguous."; }
            if (safe && !duplicate)
            {
                string[] pathParts = collisionKey.Split('/');
                for (int part = 1; part < pathParts.Length; part++)
                {
                    string ancestor = string.Join('/', pathParts.Take(part));
                    if (pathKinds.TryGetValue(ancestor, out bool ancestorIsDirectory) && !ancestorIsDirectory)
                    {
                        pathConflicts++;
                        assessment += " Parent path is already declared as a file; extraction target conflicts with an existing file.";
                        break;
                    }
                }
                if (pathKinds.TryGetValue(collisionKey, out bool existingIsDirectory) && existingIsDirectory != isDirectory)
                {
                    pathConflicts++;
                    assessment += " File/directory type conflict for the same normalized path.";
                }
                if (!isDirectory && pathKinds.Keys.Any(existing => existing.StartsWith(collisionKey + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    pathConflicts++;
                    assessment += " This file path is an ancestor of an already inventoried entry.";
                }
                pathKinds[collisionKey] = isDirectory;
            }
            long compressed = entry.CompressedLength, uncompressed = entry.Length;
            if (compressed < 0 || uncompressed < 0) throw new InvalidDataException($"ZIP entry '{original}' has a negative declared size.");
            totalUncompressed = checked(totalUncompressed + uncompressed);
            if (uncompressed > MaximumEntryUncompressedBytes) assessment += $" Declared entry size exceeds {MaximumEntryUncompressedBytes:N0} bytes.";
            double ratio = uncompressed == 0 ? 0 : compressed == 0 ? double.PositiveInfinity : (double)uncompressed / compressed;
            if (ratio > MaximumExpansionRatio) { highRatios++; assessment += $" Declared expansion ratio exceeds {MaximumExpansionRatio:N0}:1."; }
            if (isDirectory) directories++; else files++;
            if (!isDirectory && safe)
            {
                string extension = Path.GetExtension(normalized).ToLowerInvariant();
                string? family = CandidateFamily(extension);
                if (family is not null)
                    assetCandidates.Add(new ZipArchiveAssetCandidate(normalized, extension, family, uncompressed,
                        "Extension-only candidate from ZIP central-directory metadata; entry bytes and content signature were not inspected."));
            }
            entries.Add(new ZipArchiveInventoryEntry(original, normalized, compressed, uncompressed, isDirectory, isSymlink, safe, duplicate, assessment));
        }
        if (totalUncompressed > MaximumTotalUncompressedBytes)
            warnings.Add($"Aggregate declared uncompressed bytes exceed the {MaximumTotalUncompressedBytes:N0}-byte policy limit.");
        foreach (ZipArchiveInventoryEntry entry in entries)
            if (entry.UncompressedBytes > MaximumEntryUncompressedBytes)
                warnings.Add($"Entry exceeds the per-entry size limit: {entry.OriginalPath}");
        if (highRatios > 0) warnings.Add($"{highRatios:N0} entry/entries exceed the declared expansion-ratio limit.");
        if (unsafePaths > 0 || symlinks > 0 || duplicates > 0 || pathConflicts > 0)
            warnings.Add("One or more archive paths are unsafe, symbolic links, duplicates, or file/directory conflicts. Do not extract this archive.");
        cancellationToken.ThrowIfCancellationRequested();
        return new ZipArchiveInventoryReport(fullPath, archiveBytes, entries.Count, files, directories, totalUncompressed, unsafePaths, symlinks, duplicates, pathConflicts, highRatios, entries,
            assetCandidates.OrderBy(item => item.AssetFamily, StringComparer.Ordinal).ThenBy(item => item.ArchivePath, StringComparer.OrdinalIgnoreCase).ToArray(), warnings);
    }

    private static string? CandidateFamily(string extension) => extension switch
    {
        ".dds" or ".tga" or ".png" or ".jpg" or ".jpeg" or ".ktx" or ".ktx2" or ".bmp" or ".tif" or ".tiff" => "Texture",
        ".xpr" or ".xpr2" => "Texture / Console package candidate",
        ".obj" or ".fbx" or ".glb" or ".gltf" or ".dae" or ".psmb" or ".mesh" or ".ghg" or ".gsc" => "Geometry / Model",
        ".mtl" or ".mat" or ".mtlx" or ".material" => "Material",
        ".wav" or ".ogg" or ".wem" or ".bank" or ".at9" => "Audio",
        ".dat" or ".hdr" or ".pkg" or ".sfo" or ".bin" => "Container / Game data candidate",
        ".json" or ".xml" or ".txt" or ".ini" or ".cfg" or ".ntbl" => "Metadata / Configuration candidate",
        _ => null
    };

    private static bool IsUnixSymbolicLink(int attributes) => ((attributes >> 16) & 0xF000) == 0xA000;

    private static bool IsSafeRelativePath(string path, out string issue)
    {
        issue = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) { issue = "Empty or NUL-containing archive path is unsafe."; return false; }
        if (path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path) ||
            (path.Length >= 2 && char.IsLetter(path[0]) && path[1] == ':'))
        { issue = "Absolute or drive-qualified archive path is unsafe."; return false; }
        string[] segments = path.Split('/');
        if (segments.Any(segment => segment == "..")) { issue = "Parent-directory traversal segment is unsafe."; return false; }
        if (segments.Any(segment => segment.Contains(':'))) { issue = "Colon-containing path segment is unsafe on Windows targets."; return false; }
        foreach (string segment in segments)
        {
            if (segment.Length == 0) continue;
            if (segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal))
            { issue = "Trailing dots or spaces are unsafe because Windows normalizes these path names."; return false; }
            if (segment.Any(character => character < 32 || "<>\\\"|?*".Contains(character)))
            { issue = "Path contains a character that is invalid in Windows file names."; return false; }
            string deviceStem = segment.Split('.')[0].TrimEnd(' ', '.');
            if (IsReservedWindowsDeviceName(deviceStem))
            { issue = "Path uses a reserved Windows device name."; return false; }
        }
        return true;
    }

    private static bool IsReservedWindowsDeviceName(string stem)
    {
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;
        if (stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
             stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
            stem[3] is >= '1' and <= '9')
            return true;
        return false;
    }
}
