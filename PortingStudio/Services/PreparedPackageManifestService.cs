using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageFile(string RelativePath, long SizeBytes, string Sha256, string Extension);
public sealed record PreparedPackageManifest(string Schema, string PackageName, DateTimeOffset CreatedUtc, string SourceProject, string ValidationProfile, string PackageStatus, long TotalBytes, int FileCount, IReadOnlyList<PreparedPackageFile> Files, IReadOnlyList<string> Limitations);

/// <summary>Creates a reproducible inventory/checksum manifest for a prepared asset folder; it does not create an executable console build.</summary>
public sealed class PreparedPackageManifestService
{
    public PreparedPackageManifest Create(string preparedRoot, string outputJson, string sourceProject, string profileName)
    {
        if (!Directory.Exists(preparedRoot)) throw new DirectoryNotFoundException(preparedRoot);
        string root = Path.GetFullPath(preparedRoot), output = Path.GetFullPath(outputJson);
        string source = Path.GetFullPath(sourceProject);
        if (PathsOverlap(root, source)) throw new InvalidOperationException("Prepared package folder must be separate from the original source project.");
        if (File.Exists(output)) throw new IOException("Manifest output already exists; choose a new filename.");
        if (!IsWithin(root, output)) throw new InvalidOperationException("Package manifest must be written inside the prepared package folder.");
        if (HasReparsePoint(root)) throw new InvalidOperationException("Prepared package cannot contain symbolic links or reparse points.");
        var files = new List<PreparedPackageFile>();
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(Path.GetFullPath(file), output, StringComparison.OrdinalIgnoreCase)) continue;
            var info = new FileInfo(file);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException($"Reparse-point file is not accepted: {file}");
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            string hash = Convert.ToHexString(SHA256.HashData(stream));
            files.Add(new PreparedPackageFile(Path.GetRelativePath(root,file).Replace('\\','/'),info.Length,hash,info.Extension.ToLowerInvariant()));
        }
        var manifest = new PreparedPackageManifest(
            "PortingStudio.PreparedAssetPackage.v1", new DirectoryInfo(root).Name, DateTimeOffset.UtcNow,
            source, profileName,
            "Prepared asset inventory only — NOT an Xbox 360 executable or certified console package.",
            files.Sum(f=>f.SizeBytes),files.Count,files,
            ["Hashes establish package file identity, not semantic correctness.","Xbox 360 resource encoding, shader conversion, SDK packaging, executable generation and hardware/runtime validation are not performed.","Use only assets and development tools you are authorized to use."]);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output,JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));
        return manifest;
    }
    private static bool PathsOverlap(string a, string b)
    {
        static string Normalize(string value) => Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string x = Normalize(a), y = Normalize(b);
        return string.Equals(x,y,StringComparison.OrdinalIgnoreCase) || x.StartsWith(y+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) || y.StartsWith(x+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsWithin(string root,string path){string rel=Path.GetRelativePath(root,path);return !Path.IsPathRooted(rel)&&rel!=".."&&!rel.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);}
    private static bool HasReparsePoint(string root){var di=new DirectoryInfo(root);if((di.Attributes&FileAttributes.ReparsePoint)!=0)return true;return Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories).Any(p=>(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0);}
}
