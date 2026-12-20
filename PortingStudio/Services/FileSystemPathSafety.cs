using System;
using System.IO;

namespace PortingStudio.Services;

/// <summary>
/// Rejects filesystem reparse points anywhere in an existing source path before
/// a bounded game-metadata inspector reads the selected file.
/// </summary>
internal static class FileSystemPathSafety
{
    public static void RejectReparsePoints(string path, string description)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            throw new InvalidDataException($"{description} has no verifiable filesystem root.");

        string current = root;
        foreach (string segment in fullPath[root.Length..].Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new InvalidDataException($"{description} path could not be verified safely.", ex);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"{description} or one of its parent directories is a symbolic link or reparse point.");
        }
    }
}
