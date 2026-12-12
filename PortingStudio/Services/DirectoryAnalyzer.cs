
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using PortingStudio.Models;

namespace PortingStudio.Services;

/// <summary>
/// Read-only directory analyzer that classifies project assets.
/// It never modifies imported game files.
/// Symbolic links and reparse points are skipped to avoid scanning
/// outside the selected project directory.
/// </summary>
public sealed class DirectoryAnalyzer
{
    private const int MaximumDirectories = 250_000;
    private const int MaximumFiles = 1_000_000;
    private const int MaximumWarnings = 10_000;
    private static readonly HashSet<string> TextureExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".tga", ".dds",
            ".ktx", ".ktx2", ".bmp", ".tif", ".tiff",
            ".ppm", ".pgm", ".pbm", ".pnm"
        };

    private static readonly HashSet<string> ModelExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".obj", ".fbx", ".gltf", ".glb",
            ".dae", ".3ds", ".ply", ".stl"
        };

    private static readonly HashSet<string> MaterialExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".mtl", ".mat", ".material", ".materialx", ".mtlx"
        };

    private static readonly HashSet<string> AudioExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".ogg", ".mp3", ".flac",
            ".wem", ".bank", ".at9"
        };

    private static readonly HashSet<string> ArchiveExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".7z", ".rar", ".pak",
            ".bundle", ".arc", ".pkg", ".psarc", ".pfs", ".sdat"
        };

    private static readonly HashSet<string> ExecutableExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".elf", ".self",
            ".sprx", ".prx", ".xex", ".bin"
        };

    public Task<ScanReport> AnalyzeAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => Analyze(rootPath, cancellationToken),
            cancellationToken);
    }

    private static ScanReport Analyze(
        string rootPath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        cancellationToken.ThrowIfCancellationRequested();

        string normalizedRoot = Path.GetFullPath(rootPath);

        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException(
                $"The selected directory does not exist: {normalizedRoot}");
        }

        FileAttributes rootAttributes;

        try
        {
            rootAttributes = File.GetAttributes(normalizedRoot);
        }
        catch (Exception ex) when (
            ex is IOException or
            UnauthorizedAccessException or
            SecurityException)
        {
            throw new IOException(
                $"Could not inspect the selected project directory: {normalizedRoot}",
                ex);
        }

        if ((rootAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(
                "The selected project directory is a symbolic link or reparse point. " +
                "Select its actual directory instead.");
        }

        if ((rootAttributes & FileAttributes.Directory) == 0)
        {
            throw new IOException(
                "The selected project path is not a directory.");
        }

        var report = new ScanReport
        {
            RootPath = normalizedRoot
        };

        void AddWarning(string message)
        {
            if (report.Warnings.Count < MaximumWarnings - 1)
            {
                report.Warnings.Add(message);
            }
            else if (report.Warnings.Count == MaximumWarnings - 1)
            {
                report.Warnings.Add(
                    $"Additional scan warnings were omitted after the {MaximumWarnings:N0}-warning safety limit.");
            }
        }

        var pending = new Stack<string>();
        var visitedDirectories = new HashSet<string>(
            OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
        bool directoryLimitReported = false;
        bool fileLimitReached = false;

        pending.Push(normalizedRoot);
        visitedDirectories.Add(normalizedRoot);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string current = pending.Pop();

            try
            {
                foreach (string directory in Directory.EnumerateDirectories(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        FileAttributes attributes = File.GetAttributes(directory);

                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            report.Warnings.Add(
                                $"Skipped symbolic link or reparse-point directory: {directory}");
                            continue;
                        }

                        if ((attributes & FileAttributes.Directory) == 0)
                        {
                            continue;
                        }

                        string normalizedDirectory = Path.GetFullPath(directory);

                        if (visitedDirectories.Count >= MaximumDirectories)
                        {
                            if (!directoryLimitReported)
                            {
                                report.Warnings.Add(
                                    $"Directory scan stopped discovering folders after the {MaximumDirectories:N0}-directory safety limit.");
                                directoryLimitReported = true;
                            }
                            break;
                        }

                        if (!visitedDirectories.Add(normalizedDirectory))
                        {
                            report.Warnings.Add(
                                $"Skipped duplicate directory entry: {directory}");
                            continue;
                        }

                        pending.Push(normalizedDirectory);
                    }
                    catch (Exception ex) when (
                        ex is IOException or
                        UnauthorizedAccessException or
                        SecurityException)
                    {
                        report.Warnings.Add(
                            $"Could not inspect directory '{directory}': {ex.Message}");
                    }
                }

                report.DirectoryCount++;
            }
            catch (UnauthorizedAccessException)
            {
                report.Warnings.Add(
                    $"Access denied while listing directories: {current}");
            }
            catch (IOException ex)
            {
                report.Warnings.Add(
                    $"Could not read directory '{current}': {ex.Message}");
            }
            catch (SecurityException ex)
            {
                report.Warnings.Add(
                    $"Security restriction while reading directory '{current}': {ex.Message}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                foreach (string path in Directory.EnumerateFiles(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        FileAttributes attributes = File.GetAttributes(path);

                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            report.Warnings.Add(
                                $"Skipped symbolic link or reparse-point file: {path}");
                            continue;
                        }

                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            continue;
                        }

                        var info = new FileInfo(path);
                        info.Refresh();

                        if (!info.Exists)
                        {
                            report.Warnings.Add(
                                $"File disappeared before it could be inspected: {path}");
                            continue;
                        }

                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            report.Warnings.Add(
                                $"Skipped symbolic link or reparse-point file: {path}");
                            continue;
                        }

                        if (report.Files.Count >= MaximumFiles)
                        {
                            report.Warnings.Add(
                                $"Directory scan stopped collecting files after the {MaximumFiles:N0}-file safety limit.");
                            fileLimitReached = true;
                            break;
                        }

                        string extension = info.Extension.ToLowerInvariant();
                        string relativePath = Path.GetRelativePath(
                                normalizedRoot,
                                info.FullName)
                            .Replace(Path.DirectorySeparatorChar, '/')
                            .Replace(Path.AltDirectorySeparatorChar, '/');

                        report.Files.Add(new FileRecord(
                            RelativePath: relativePath,
                            Extension: extension,
                            SizeBytes: info.Length,
                            Category: Categorize(extension)));
                    }
                    catch (Exception ex) when (
                        ex is IOException or
                        UnauthorizedAccessException or
                        SecurityException)
                    {
                        report.Warnings.Add(
                            $"Could not inspect file '{path}': {ex.Message}");
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                report.Warnings.Add(
                    $"Access denied while listing files: {current}");
            }
            catch (IOException ex)
            {
                report.Warnings.Add(
                    $"Could not list files in '{current}': {ex.Message}");
            }
            catch (SecurityException ex)
            {
                report.Warnings.Add(
                    $"Security restriction while listing files in '{current}': {ex.Message}");
            }

            if (fileLimitReached)
                break;
        }

        cancellationToken.ThrowIfCancellationRequested();

        report.Files.Sort((first, second) =>
        {
            int insensitive = StringComparer.OrdinalIgnoreCase.Compare(
                first.RelativePath, second.RelativePath);
            return insensitive != 0
                ? insensitive
                : StringComparer.Ordinal.Compare(first.RelativePath, second.RelativePath);
        });

        return report;
    }

    private static string Categorize(string extension)
    {
        if (TextureExtensions.Contains(extension))
            return "Texture";

        if (ModelExtensions.Contains(extension))
            return "3D Model";

        if (MaterialExtensions.Contains(extension))
            return "Material";

        if (AudioExtensions.Contains(extension))
            return "Audio";

        if (ArchiveExtensions.Contains(extension))
            return "Archive / Container";

        if (ExecutableExtensions.Contains(extension))
            return "Executable / Binary";

        if (extension == ".sfo")
            return "Console Metadata";

        if (extension is
            ".json" or ".xml" or ".yaml" or ".yml" or
            ".ini" or ".cfg" or ".txt")
        {
            return "Configuration / Text";
        }

        if (extension is
            ".shader" or ".glsl" or ".hlsl" or ".cg" or ".fx")
        {
            return "Shader";
        }

        return string.IsNullOrWhiteSpace(extension)
            ? "No extension"
            : "Other";
    }
}