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

    /// <summary>
    /// Removes an application-owned staging tree without using recursive
    /// Directory.Delete. Reparse-point entries are removed as links themselves
    /// and are never traversed into their targets.
    /// </summary>
    public static void DeleteDirectoryTreeWithoutFollowingReparsePoints(
        string path, string description)
    {
        string fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
            return;

        RejectReparsePoints(fullPath, description);
        DeleteContents(fullPath, description);
        Directory.Delete(fullPath, recursive: false);
    }

    private static void DeleteContents(string directory, string description)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new InvalidDataException(
                    $"{description} entry could not be inspected safely: {Path.GetFileName(entry)}", ex);
            }

            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
            if (isReparsePoint)
            {
                // Delete the link/junction itself. Never enumerate its target.
                if (isDirectory)
                    Directory.Delete(entry, recursive: false);
                else
                    File.Delete(entry);
            }
            else if (isDirectory)
            {
                DeleteContents(entry, description);
                Directory.Delete(entry, recursive: false);
            }
            else
            {
                File.Delete(entry);
            }
        }
    }
}
