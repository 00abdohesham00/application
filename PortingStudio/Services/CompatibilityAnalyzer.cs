
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using PortingStudio.Models;

namespace PortingStudio.Services;

/// <summary>
/// Structural asset validation. Profile values are recommendations,
/// never console certification.
/// </summary>
public sealed class CompatibilityAnalyzer
{
    private const int MaximumReportedIssues = 10_000;
    private const long MaximumObjInspectionBytes = 256L * 1024 * 1024;
    private const long MaximumMtlInspectionBytes = 32L * 1024 * 1024;
    private const int MaximumInspectionLines = 5_000_000;
    private const int MaximumMtlInspectionLines = 500_000;
    private const int MaximumInspectionLineLength = 1_000_000;
    private static readonly HashSet<string> TextureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".tga", ".dds", ".ktx", ".ktx2",
        ".bmp", ".tif", ".tiff", ".ppm", ".pgm", ".pbm", ".pnm"
    };

    private static readonly HashSet<string> RasterExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"
    };

    private static readonly HashSet<string> MaterialTextureCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "map_Ka", "map_Kd", "map_Ks", "map_Ke", "map_Ns", "map_d",
        "map_Pr", "map_Pm", "map_ORM", "bump", "map_Bump", "disp", "decal", "refl", "norm"
    };

    private static readonly HashSet<string> SupportedMaterialCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "newmtl", "Ka", "Kd", "Ks", "Ke", "Ns", "Ni", "d", "Tr", "illum",
        "Pr", "Pm", "map_Ka", "map_Kd", "map_Ks", "map_Ke", "map_Ns", "map_d",
        "map_Pr", "map_Pm", "map_ORM", "bump", "map_Bump", "disp", "decal", "refl", "norm"
    };

    private static readonly HashSet<string> KnownInspectable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".obj", ".mtl", ".ppm", ".txt", ".json", ".xml", ".ini", ".cfg",
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".tga", ".dds",
        ".fbx", ".gltf", ".glb", ".hlsl", ".glsl", ".cg", ".fx", ".shader", ".wav", ".ogg", ".mp3",
        ".zip", ".pak", ".xex", ".self", ".sprx", ".pkg", ".psarc", ".pfs", ".sdat", ".sfo", ".prx", ".elf"
    };

    private readonly ObjModelInspector _objInspector = new();
    private readonly MeshQualityAnalyzer _meshQualityAnalyzer = new();
    private readonly MeshTopologyAnalyzer _topologyAnalyzer = new();
    private readonly PpmTextureInspector _ppmInspector = new();

    public CompatibilityReport Analyze(
        ScanReport scanReport,
        CancellationToken cancellationToken = default) =>
        Analyze(scanReport, CompatibilityProfile.BuiltIns[0], cancellationToken);

    public CompatibilityReport Analyze(
        ScanReport scanReport,
        CompatibilityProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scanReport);
        ArgumentNullException.ThrowIfNull(profile);

        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(scanReport.RootPath))
            throw new DirectoryNotFoundException(
                $"Project directory does not exist: {scanReport.RootPath}");

        string root = Path.GetFullPath(scanReport.RootPath);

        var report = new CompatibilityReport
        {
            RootPath = root,
            ScannedAtUtc = scanReport.ScannedAtUtc,
            ProfileId = profile.Id,
            ProfileName = profile.Name,
            TargetPlatform = profile.TargetPlatform,
            ProfileAssumptions = profile.BudgetBasis,
            RecommendedMaxTextureDimension = profile.RecommendedMaxTextureDimension,
            RecommendedTextureMemoryBudgetBytes = profile.RecommendedTextureMemoryBudgetBytes,
            RecommendedMaxTrianglesPerModel = profile.RecommendedMaxTrianglesPerModel
        };

        report.SupportedPreparationOutputs.AddRange(profile.SupportedPreparationOutputs);

        foreach (var rule in profile.SeverityRules)
            report.SeverityRules[rule.Key] = rule.Value;

        report.ConversionRecommendations.Add(
            "Convert inspected PPM and supported raster/TGA textures to PNG, BMP, JPEG or TIFF for downstream tooling; this is not Xbox-specific encoding.");

        report.ConversionRecommendations.Add(
            "Prepare structurally valid OBJ polygons using planar concave ear clipping where supported; inspect any warned fan-triangulation fallback, skipped invalid faces and copied dependencies.");

        report.ConversionRecommendations.Add(
            "Identify and add dedicated parsers for unverified model, shader, audio, archive and proprietary formats before porting.");

        report.Limitations.Add(
            "Structural validation does not prove runtime or hardware compatibility with an Xbox 360.");

        report.Limitations.Add(
            "PS4 PKG, PSARC and PFS headers/tables plus SELF/SPRX and ELF headers are structurally inspected only; archive extraction, PFS decryption, SELF signature verification/decryption and executable conversion are not implemented.");

        report.Limitations.Add(
            "Texture memory includes an uncompressed RGBA estimate and alternative logical BC1/BC2/BC3/BC5 block-compressed mip-chain estimates. These alternatives are planning comparisons only; actual allocation depends on supported GPU formats, Xenos tiling/swizzling, pitch, alignment, mip policy and runtime use.");

        report.Limitations.Add(
            "OBJ planar concave polygons use ear clipping; self-intersecting, non-planar and degenerate polygons are skipped rather than emitted through an unsafe fan-triangulation fallback.");

        report.ChecksNotPerformed.AddRange(
        [
            "Xbox 360 GPU format acceptance and texture swizzle validation",
            "Runtime shader compilation and instruction limits",
            "Console memory allocation, tiling and residency behavior",
            "Game-engine scene, animation, physics and scripting compatibility",
            "Executable and proprietary asset-container conversion"
        ]);

        var safeFiles = new List<(FileRecord Record, string FullPath)>();

        foreach (FileRecord file in scanReport.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryResolveInsideRoot(root, file.RelativePath, out string fullPath))
            {
                Add(
                    report,
                    "Critical",
                    "Suspicious asset path",
                    file.RelativePath,
                    "The relative asset path resolves outside the selected project directory or is invalid.",
                    "Remove path traversal segments and rescan the project.");

                continue;
            }

            try
            {
                if (File.Exists(fullPath) &&
                    (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                {
                    Add(
                        report,
                        "Critical",
                        "Symbolic link or reparse-point asset",
                        file.RelativePath,
                        "The asset is a filesystem link and may resolve outside the project root.",
                        "Replace it with a regular in-project file before preparation.");

                    continue;
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Add(
                    report,
                    "Warning",
                    "Asset attributes unavailable",
                    file.RelativePath,
                    ex.Message,
                    "Check file permissions and rescan.");

                continue;
            }

            safeFiles.Add((file, fullPath));

            if (!File.Exists(fullPath))
            {
                Add(
                    report,
                    "Warning",
                    "Missing asset",
                    file.RelativePath,
                    "The file was listed during scanning but is no longer present.",
                    "Restore the file or run a fresh scan.");

                continue;
            }

            try
            {
                var info = new FileInfo(fullPath);

                if (info.Length == 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Empty file",
                        file.RelativePath,
                        "The asset has a zero-byte file length.",
                        "Confirm that the file is intentionally empty or restore/re-export it.");
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Add(
                    report,
                    "Warning",
                    "Asset metadata unavailable",
                    file.RelativePath,
                    ex.Message,
                    "Check permissions and rescan.");
            }
        }

        AnalyzeGameManifest(root, safeFiles, report, cancellationToken);
        AnalyzeConsoleContainers(safeFiles, report, cancellationToken);

        foreach (var group in safeFiles
                     .GroupBy(
                         x => Path.GetFileName(x.Record.RelativePath),
                         StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            Add(
                report,
                "Info",
                "Duplicate filename",
                string.Join("; ", group.Select(x => x.Record.RelativePath)),
                $"{group.Count()} files share the filename '{group.Key}'. This is not necessarily an error, but can create collisions in flat export pipelines.",
                "Keep directory structure in exports or rename colliding files before flattening.");
        }

        AnalyzeModels(root, safeFiles, report, profile, cancellationToken);
        AnalyzeTextures(root, safeFiles, report, profile, cancellationToken);
        AnalyzeMaterials(root, safeFiles, report, profile, cancellationToken);
        AnalyzeShaders(safeFiles, report, cancellationToken);

        foreach (var item in safeFiles.Where(x =>
                     report.Assets.All(a => !a.Asset.Equals(x.Record.RelativePath, StringComparison.OrdinalIgnoreCase)) &&
                     ((!KnownInspectable.Contains(x.Record.Extension) &&
                       (x.Record.Category is "Other" or "No extension")) ||
                      (x.Record.Category == "3D Model" &&
                       !x.Record.Extension.Equals(".obj", StringComparison.OrdinalIgnoreCase)) ||
                      ((x.Record.Category is "Archive / Container" or "Executable / Binary" or "Shader" or "Audio") &&
                       !IsConsoleContainerExtension(x.Record.Extension)) ||
                      (x.Record.Category == "Material" &&
                       !x.Record.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase)))))
        {
            Add(
                report,
                Severity(profile, "UnsupportedFormat", "Unknown"),
                "Unsupported or unverified asset",
                item.Record.RelativePath,
                $"No parser or format-specific validator is implemented for '{item.Record.Extension}'.",
                "Identify the source format and add a dedicated decoder/converter before relying on this asset.");
        }

        foreach (string warning in scanReport.Warnings)
        {
            Add(
                report,
                "Warning",
                "Directory scan warning",
                root,
                warning,
                "Check directory permissions and repeat the scan.");
        }

        foreach (var item in safeFiles.Where(x =>
                     report.Assets.All(a =>
                         !a.Asset.Equals(x.Record.RelativePath, StringComparison.OrdinalIgnoreCase))))
        {
            report.Assets.Add(new AssetValidationResult
            {
                Asset = item.Record.RelativePath,
                AssetType = item.Record.Category,
                StructuralStatus = !File.Exists(item.FullPath)
                    ? "Missing"
                    : item.Record.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase)
                        ? "Dependency checked"
                        : "Not inspected by current parser",
                PlatformStatus = "Unverified",
                SizeBytes = item.Record.SizeBytes,
                Notes =
                [
                    item.Record.Extension.Equals(".mtl", StringComparison.OrdinalIgnoreCase)
                        ? "Material definitions and common texture dependencies were inspected."
                        : "Inventory entry only; no dedicated format validator is implemented for this asset type."
                ]
            });
        }

        // Count distinct assets with an actual structural result.
        // Do not add issue counts to this number: issues often describe
        // the same asset and would otherwise inflate the result.
        report.VerifiedCheckCount = report.Assets
            .Count(a => IsOneOf(
                a.StructuralStatus,
                "Valid",
                "Needs preparation",
                "Invalid",
                "Dimensions inspected",
                "Dependency checked"));

        // Unknown checks are counted by distinct asset reference.
        // An asset with several unknown MTL properties is still one asset.
        var unknownAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var issue in report.Issues.Where(i =>
                     NormalizeSeverity(i.Severity) == "Unknown"))
        {
            unknownAssets.Add(issue.Asset);
        }

        foreach (var asset in report.Assets.Where(a =>
                     IsOneOf(a.StructuralStatus, "Not inspected by current parser", "Not decoded")))
        {
            unknownAssets.Add(asset.Asset);
        }

        if (report.SuppressedIssueCount > 0)
        {
            report.Issues.Add(new CompatibilityIssue
            {
                Severity = "Warning",
                Category = "Diagnostic output limit",
                Asset = string.Empty,
                Message = $"{report.SuppressedIssueCount:N0} additional diagnostic entries were suppressed after the 9,999-detail limit. Severity totals and readiness scoring include the suppressed entries.",
                Recommendation = "Review the affected project assets and use focused inspection or smaller project subsets to see individual findings.",
                CheckStatus = "Checked"
            });
        }

        report.UnknownCheckCount = unknownAssets.Count;

        int deductions = checked(report.Issues.Sum(i =>
            NormalizeSeverity(i.Severity) switch
            {
                "Critical" => 20,
                "Warning" => 7,
                "Info" => 1,
                _ => 0
            }) +
            report.SuppressedCriticalIssueCount * 20 +
            report.SuppressedWarningIssueCount * 7 +
            report.SuppressedInfoIssueCount);

        report.ReadinessScore = Math.Clamp(100 - deductions, 0, 100);

        report.Rating = report.ReadinessScore switch
        {
            >= 90 => "Good structural readiness",
            >= 75 => "Mostly ready — review issues",
            >= 50 => "Needs significant work",
            >= 25 => "Poor — major repairs required",
            _ => "Not ready for preparation"
        };

        return report;
    }

    private static bool IsConsoleContainerExtension(string extension) =>
        extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".psarc", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".pfs", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".sdat", StringComparison.OrdinalIgnoreCase);

    private static void AnalyzeConsoleContainers(
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CancellationToken cancellationToken)
    {
        foreach (var item in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string extension = item.Record.Extension;

            if (extension.Equals(".pfs", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    IReadOnlyList<string> details = ValidatePfsHeader(item.FullPath, cancellationToken);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 PFS filesystem image",
                        StructuralStatus = "Superblock inspected",
                        PlatformStatus = "PFS superblock inspected; inode traversal, signature checks and encrypted payload access are not implemented",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = details.ToList()
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 PFS filesystem image",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "PFS inspection failed", item.Record.RelativePath,
                        ex.Message, "Check whether the image is a plaintext PS4 PFS superblock. Encrypted PKG/PFS payloads are not decrypted or traversed.");
                }
                continue;
            }

            if (extension.Equals(".psarc", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    IReadOnlyList<string> details = ValidatePsarcHeader(item.FullPath, cancellationToken);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PSARC archive",
                        StructuralStatus = "Header and table inspected",
                        PlatformStatus = "PSARC table and block ranges inspected; decompression and extraction are not implemented",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = details.ToList()
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PSARC archive",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "PSARC inspection failed", item.Record.RelativePath,
                        ex.Message, "Check the PSARC header, TOC entries and block ranges. Archive decompression and extraction are not performed.");
                }
                continue;
            }

            if (extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    IReadOnlyList<string> details = ValidatePkgHeader(item.FullPath, cancellationToken);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 PKG package",
                        StructuralStatus = "Header inspected",
                        PlatformStatus = "PKG header inspected; PFS decryption, signature verification and extraction are not implemented",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = details.ToList()
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 PKG package",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "PKG inspection failed", item.Record.RelativePath,
                        ex.Message, "Check the PS4 PKG header and table bounds. Protected PFS contents are not decrypted or extracted.");
                }
                continue;
            }

            if (IsConsoleContainerExtension(extension))
            {
                string format = extension.ToLowerInvariant() switch
                {
                    ".pkg" => "PS4 package candidate",
                    ".psarc" => "PSARC archive candidate",
                    ".pfs" => "PFS filesystem container candidate",
                    ".sdat" => "SDAT data container candidate",
                    _ => "Console container candidate"
                };

                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = format,
                    StructuralStatus = "Identified by extension only",
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes =
                    [
                        "The extension is recognized for inventory purposes only; the file header, encryption, contents and integrity have not been validated.",
                        "No extraction, decryption or proprietary container conversion is implemented."
                    ]
                });

                Add(
                    report,
                    "Unknown",
                    "Console container requires dedicated parser",
                    item.Record.RelativePath,
                    format + " was identified from its filename extension only. Its binary format and contents remain unverified.",
                    "Use a lawful, format-specific extractor or parser, then rescan the extracted assets. Do not treat extension detection as proof of a valid PS4 package.");
                continue;
            }

            bool selfExtension = extension.Equals(".self", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".sprx", StringComparison.OrdinalIgnoreCase);
            bool selfMagicCandidate = (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".prx", StringComparison.OrdinalIgnoreCase)) &&
                HasSelfMagic(item.FullPath);
            if (selfExtension || selfMagicCandidate)
            {
                try
                {
                    IReadOnlyList<string> details = ValidateSelfHeader(item.FullPath, cancellationToken);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 SELF/SPRX executable container",
                        StructuralStatus = "Header inspected",
                        PlatformStatus = "SELF segment layout inspected; signatures, encryption and executable contents remain unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = details.ToList()
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PS4 SELF/SPRX executable container",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "SELF/SPRX inspection failed", item.Record.RelativePath,
                        ex.Message, "Check the SELF header and segment ranges. This tool does not verify signatures, decrypt segments or convert the executable.");
                }
                continue;
            }

            bool elfExtension = extension.Equals(".elf", StringComparison.OrdinalIgnoreCase);
            bool elfMagicCandidate =
                (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".prx", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".o", StringComparison.OrdinalIgnoreCase)) &&
                HasElfMagic(item.FullPath);
            if (elfExtension || elfMagicCandidate)
            {
                try
                {
                    IReadOnlyList<string> details = ValidateElfHeader(item.FullPath, cancellationToken);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "ELF executable/object",
                        StructuralStatus = "Header inspected",
                        PlatformStatus = "ELF structure inspected; PS4 signing and runtime compatibility unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = details.ToList()
                    });
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or
                    UnauthorizedAccessException or NotSupportedException or OverflowException or ArgumentException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "ELF executable/object",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "ELF inspection failed", item.Record.RelativePath,
                        ex.Message, "Check the ELF header and table bounds. This inspector does not validate PS4 SELF signing or decrypt protected executables.");
                }
                continue;
            }

            if (!extension.Equals(".sfo", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                IReadOnlyList<string> details = ValidateSfo(item.FullPath);
                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "PARAM.SFO metadata",
                    StructuralStatus = "Valid",
                    PlatformStatus = "Metadata only; game compatibility unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = details.ToList()
                });
            }
            catch (Exception ex) when (
                ex is IOException or InvalidDataException or OverflowException or
                UnauthorizedAccessException or ArgumentException)
            {
                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "PARAM.SFO metadata",
                    StructuralStatus = "Invalid",
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = [ex.Message]
                });

                Add(
                    report,
                    "Warning",
                    "Invalid SFO metadata structure",
                    item.Record.RelativePath,
                    ex.Message,
                    "Restore or re-export the PARAM.SFO metadata file and run the analysis again.");
            }
        }
    }

    private static IReadOnlyList<string> ValidatePfsHeader(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int headerSize = 0x50;
        const ulong pfsFormatMagic = 20130315;
        const uint minimumBlockSize = 4096;
        const uint maximumBlockSize = 32 * 1024 * 1024;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < headerSize)
            throw new InvalidDataException("PFS file is shorter than its 0x50-byte superblock.");

        byte[] header = new byte[headerSize];
        stream.ReadExactly(header);

        ulong version = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0, 8));
        ulong format = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8, 8));
        byte clean = header[0x19];
        byte readOnly = header[0x1A];
        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x1C, 2));
        uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x20, 4));
        uint backupCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x24, 4));
        ulong blockCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x28, 8));
        ulong inodeCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x30, 8));
        ulong dataBlockCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x38, 8));
        ulong inodeBlockCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x40, 8));
        ulong superRootInode = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(0x48, 8));

        if (version != 1)
            throw new NotSupportedException($"PFS version {version} is not a supported PS4 version.");
        if (format != pfsFormatMagic)
            throw new InvalidDataException("PFS superblock format marker is invalid; expected 20130315.");
        if (blockSize < minimumBlockSize || blockSize > maximumBlockSize ||
            (blockSize & (blockSize - 1)) != 0)
            throw new InvalidDataException("PFS block size must be a power of two between 4 KiB and 32 MiB.");
        if ((mode & ~0x000F) != 0)
            throw new NotSupportedException("PFS mode contains unknown bits.");
        if (clean > 1 || readOnly > 1)
            throw new InvalidDataException("PFS clean and read-only fields must each be 0 or 1.");
        if (blockCount == 0)
            throw new InvalidDataException("PFS declared filesystem block count is zero.");
        ulong declaredFilesystemBytes = checked(blockCount * blockSize);
        if (declaredFilesystemBytes > (ulong)stream.Length)
            throw new InvalidDataException(
                $"PFS declares {declaredFilesystemBytes:N0} filesystem bytes but the file contains only {stream.Length:N0} bytes.");
        if (dataBlockCount > blockCount || inodeBlockCount > blockCount)
            throw new InvalidDataException("PFS data-block or inode-block count exceeds the declared filesystem block count.");
        if (inodeCount == 0 || inodeBlockCount == 0 || superRootInode >= inodeCount)
            throw new InvalidDataException("PFS inode counts or super-root inode index are inconsistent.");

        return
        [
            $"PFS version {version}; block size {blockSize}; backup headers: {backupCount}; clean: {(clean == 1 ? "yes" : "no")}; read-only: {(readOnly == 1 ? "yes" : "no")}.",
            $"Mode 0x{mode:X4}: signature bit {((mode & 1) != 0 ? "set" : "clear")}; inode width {((mode & 2) != 0 ? "64-bit" : "32-bit")}; encrypted: {(mode & 4) != 0}; case-insensitive: {(mode & 8) != 0}.",
            $"Filesystem blocks: {blockCount}; inodes: {inodeCount}; inode blocks: {inodeBlockCount}; data blocks: {dataBlockCount}; super-root inode: {superRootInode}.",
            $"Declared filesystem span: {declaredFilesystemBytes:N0} bytes; physical file length: {stream.Length:N0} bytes.",
            "PFS superblock fields and basic metadata consistency were inspected; filesystem traversal, per-block signatures, encryption and embedded PFSC decompression were not performed."
        ];
    }

    private static IReadOnlyList<string> ValidatePsarcHeader(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int headerSize = 0x20;
        const int minimumEntrySize = 30;
        const uint maximumEntries = 1_000_000;
        const ulong maximumBlockEntries = 10_000_000;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < headerSize)
            throw new InvalidDataException("PSARC file is shorter than its 32-byte header.");

        Span<byte> header = stackalloc byte[headerSize];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("PSAR"u8))
            throw new InvalidDataException("PSARC magic is invalid; expected PSAR.");

        uint version = BinaryPrimitives.ReadUInt32BigEndian(header[4..8]);
        string compression = Encoding.ASCII.GetString(header[8..12]);
        uint tocLength = BinaryPrimitives.ReadUInt32BigEndian(header[12..16]);
        uint entrySize = BinaryPrimitives.ReadUInt32BigEndian(header[16..20]);
        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(header[20..24]);
        uint blockSize = BinaryPrimitives.ReadUInt32BigEndian(header[24..28]);
        uint archiveFlags = BinaryPrimitives.ReadUInt32BigEndian(header[28..32]);

        if (compression is not ("zlib" or "lzma" or "\0\0\0\0"))
            throw new NotSupportedException($"PSARC compression type '{compression}' is not supported for structural inspection.");
        if (entryCount == 0 || entryCount > maximumEntries)
            throw new InvalidDataException("PSARC entry count is zero or exceeds the 1,000,000-entry inspection limit.");
        if (entrySize < minimumEntrySize || entrySize > 4096)
            throw new InvalidDataException("PSARC TOC entry size is outside the supported range.");
        if (blockSize == 0 || blockSize > 64 * 1024 * 1024)
            throw new InvalidDataException("PSARC block size is zero or exceeds the 64 MB inspection limit.");
        if ((archiveFlags & ~0x3u) != 0)
            throw new NotSupportedException("PSARC archive flags contain unsupported bits.");

        ulong entryTableEnd = checked((ulong)headerSize + (ulong)entrySize * entryCount);
        if (entryTableEnd > tocLength || tocLength > (ulong)stream.Length)
            throw new InvalidDataException("PSARC TOC or block-size table extends beyond the declared TOC/file bounds.");

        const int blockSizeEntryWidth = 2; // PSARC block-size entries are always big-endian UInt16 values.
        ulong blockTableBytes = tocLength - entryTableEnd;
        if (blockTableBytes % (uint)blockSizeEntryWidth != 0)
            throw new InvalidDataException("PSARC block-size table length is not aligned to its entry width.");
        ulong blockEntryCount = blockTableBytes / (uint)blockSizeEntryWidth;
        if (blockEntryCount > maximumBlockEntries)
            throw new InvalidDataException("PSARC block-size table exceeds the 10,000,000-entry inspection limit.");

        byte[] entry = new byte[checked((int)entrySize)];
        byte[] blockSizeBytes = new byte[blockSizeEntryWidth];
        ulong totalStoredBytes = 0;
        ulong totalUncompressedBytes = 0;
        var referencedBlockRanges = new List<(ulong Start, ulong End)>();
        var storedDataRanges = new List<(ulong Start, ulong End, uint EntryIndex)>();

        ulong ReadUInt40(ReadOnlySpan<byte> value)
        {
            ulong result = 0;
            for (int i = 0; i < 5; i++)
                result = (result << 8) | value[i];
            return result;
        }

        for (uint index = 0; index < entryCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = checked(headerSize + (long)index * entrySize);
            stream.ReadExactly(entry);

            uint blockIndex = BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(16, 4));
            ulong uncompressedSize = ReadUInt40(entry.AsSpan(20, 5));
            ulong dataOffset = ReadUInt40(entry.AsSpan(25, 5));
            ulong blocksRequired = uncompressedSize == 0
                ? 0
                : checked((uncompressedSize + blockSize - 1) / blockSize);

            if ((ulong)blockIndex > blockEntryCount ||
                blocksRequired > blockEntryCount - blockIndex)
                throw new InvalidDataException($"PSARC TOC entry {index} references block-size entries outside the table.");

            if (blocksRequired > 0)
                referencedBlockRanges.Add(((ulong)blockIndex, (ulong)blockIndex + blocksRequired));

            ulong storedBytes = 0;
            for (ulong block = 0; block < blocksRequired; block++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ulong blockTablePosition = entryTableEnd + ((ulong)blockIndex + block) * (uint)blockSizeEntryWidth;
                stream.Position = checked((long)blockTablePosition);
                stream.ReadExactly(blockSizeBytes);
                ulong storedBlockSize = blockSizeEntryWidth switch
                {
                    1 => blockSizeBytes[0],
                    2 => BinaryPrimitives.ReadUInt16BigEndian(blockSizeBytes),
                    _ => BinaryPrimitives.ReadUInt32BigEndian(blockSizeBytes)
                };

                // A zero size marker denotes a raw/uncompressed block.
                // The final block may be shorter than the configured block size.
                if (storedBlockSize == 0)
                    storedBlockSize = Math.Min((ulong)blockSize, uncompressedSize - block * blockSize);

                storedBytes = checked(storedBytes + storedBlockSize);
            }

            if (storedBytes > 0)
            {
                if (dataOffset < tocLength || dataOffset > (ulong)stream.Length ||
                    storedBytes > (ulong)stream.Length - dataOffset)
                    throw new InvalidDataException($"PSARC TOC entry {index} has a stored data range outside the archive.");

                storedDataRanges.Add((dataOffset, checked(dataOffset + storedBytes), index));
            }

            totalStoredBytes = checked(totalStoredBytes + storedBytes);
            totalUncompressedBytes = checked(totalUncompressedBytes + uncompressedSize);
        }

        referencedBlockRanges.Sort((left, right) => left.Start.CompareTo(right.Start));
        ulong expectedBlockIndex = 0;
        foreach ((ulong start, ulong end) in referencedBlockRanges)
        {
            if (start != expectedBlockIndex)
                throw new InvalidDataException("PSARC block-size table contains overlapping or unreferenced block entries.");
            expectedBlockIndex = end;
        }
        if (expectedBlockIndex != blockEntryCount)
            throw new InvalidDataException("PSARC block-size table contains unreferenced block entries.");

        // Every TOC entry owns a distinct contiguous payload range. Overlapping
        // ranges can make two logical files alias the same bytes or cause one
        // entry to read another entry's payload.
        storedDataRanges.Sort((left, right) => left.Start.CompareTo(right.Start));
        for (int index = 1; index < storedDataRanges.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var previous = storedDataRanges[index - 1];
            var current = storedDataRanges[index];
            if (current.Start < previous.End)
                throw new InvalidDataException(
                    $"PSARC TOC entries {previous.EntryIndex} and {current.EntryIndex} have overlapping stored data ranges.");
        }

        return
        [
            $"PSARC version 0x{version:X8}; compression: {(compression == "\0\0\0\0" ? "none" : compression)}; entries: {entryCount}.",
            $"TOC length: {tocLength} bytes; entry size: {entrySize}; block size: {blockSize}; block-size entry width: {blockSizeEntryWidth}; block-size entries: {blockEntryCount}; flags: 0x{archiveFlags:X8}.",
            $"Declared uncompressed entry bytes: {totalUncompressedBytes}; summed stored block bytes: {totalStoredBytes}.",
            "PSARC header, TOC entry block references and stored block ranges were inspected; manifest decompression, file decompression and archive extraction were not performed."
        ];
    }

    private static IReadOnlyList<string> ValidatePkgHeader(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int minimumHeaderSize = 0x1000;
        const int entrySize = 0x20;
        const uint maximumEntries = 1_000_000;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < minimumHeaderSize)
            throw new InvalidDataException("PS4 PKG is shorter than its 0x1000-byte header.");

        byte[] header = new byte[minimumHeaderSize];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4)) != 0x7F434E54)
            throw new InvalidDataException("PS4 PKG magic is invalid; expected 7F 43 4E 54.");

        uint packageType = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        uint fileCount = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12, 4));
        uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16, 4));
        ushort duplicateEntryCount = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(22, 2));
        uint tableOffset = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(24, 4));
        ulong bodyOffset = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(32, 8));
        ulong bodySize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(40, 8));
        ulong contentOffset = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(48, 8));
        ulong contentSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(56, 8));
        string contentId = Encoding.ASCII.GetString(header, 0x40, 0x24).TrimEnd('\0', ' ');

        if (entryCount > ushort.MaxValue || fileCount > maximumEntries || fileCount > entryCount)
            throw new InvalidDataException("PS4 PKG file or entry count is outside the supported header range.");
        if (duplicateEntryCount != entryCount)
            throw new InvalidDataException("PS4 PKG duplicate entry-count fields disagree.");

        static bool RangeInsideFile(ulong offset, ulong size, ulong length) =>
            offset <= length && size <= length - offset;

        ulong fileLength = (ulong)stream.Length;
        if (bodySize > 0 && !RangeInsideFile(bodyOffset, bodySize, fileLength))
            throw new InvalidDataException("PS4 PKG body range extends beyond the file.");
        if (contentSize > 0 && !RangeInsideFile(contentOffset, contentSize, fileLength))
            throw new InvalidDataException("PS4 PKG content range extends beyond the file.");

        ulong totalEntryPayloadBytes = 0;
        uint paramSfoEntries = 0;
        uint paramSfoOffset = 0;
        uint paramSfoSize = 0;
        bool paramSfoEncrypted = false;
        uint filenameTableEntries = 0;
        uint encryptedEntries = 0;
        uint plaintextEntries = 0;
        var encryptionKeySlots = new SortedDictionary<uint, uint>();
        if (entryCount > 0)
        {
            ulong tableEnd = checked((ulong)tableOffset + (ulong)entryCount * entrySize);
            if (tableOffset < minimumHeaderSize || tableEnd > (ulong)stream.Length)
                throw new InvalidDataException("PS4 PKG entry table extends beyond the file.");

            byte[] tableEntry = new byte[0x20];
            for (uint index = 0; index < entryCount; index++)
            {
                stream.Position = checked((long)tableOffset + (long)index * 0x20);
                stream.ReadExactly(tableEntry);

                uint entryId = BinaryPrimitives.ReadUInt32BigEndian(tableEntry.AsSpan(0, 4));
                uint flags1 = BinaryPrimitives.ReadUInt32BigEndian(tableEntry.AsSpan(8, 4));
                uint flags2 = BinaryPrimitives.ReadUInt32BigEndian(tableEntry.AsSpan(12, 4));
                uint payloadOffset = BinaryPrimitives.ReadUInt32BigEndian(tableEntry.AsSpan(16, 4));
                uint payloadSize = BinaryPrimitives.ReadUInt32BigEndian(tableEntry.AsSpan(20, 4));

                if ((flags1 & 0x80000000) != 0)
                {
                    encryptedEntries++;
                    uint keySlot = (flags2 >> 12) & 0xF;
                    encryptionKeySlots[keySlot] = encryptionKeySlots.GetValueOrDefault(keySlot) + 1;
                }
                else
                {
                    plaintextEntries++;
                }

                if (payloadSize > 0 &&
                    (payloadOffset < minimumHeaderSize ||
                     payloadOffset > (ulong)stream.Length ||
                     payloadSize > (ulong)stream.Length - payloadOffset))
                    throw new InvalidDataException($"PS4 PKG file-table entry {index} has a payload range outside the package.");

                if (payloadSize > 0 && bodySize > 0 &&
                    ((ulong)payloadOffset < bodyOffset ||
                     (ulong)payloadOffset > bodyOffset + bodySize ||
                     payloadSize > bodyOffset + bodySize - payloadOffset))
                    throw new InvalidDataException($"PS4 PKG file-table entry {index} payload is outside the declared package body range.");

                totalEntryPayloadBytes = checked(totalEntryPayloadBytes + payloadSize);
                if (entryId == 0x1000)
                {
                    paramSfoEntries++;
                    if (paramSfoEntries > 1)
                        throw new InvalidDataException("PS4 PKG contains more than one PARAM.SFO entry.");
                    paramSfoOffset = payloadOffset;
                    paramSfoSize = payloadSize;
                    paramSfoEncrypted = (flags1 & 0x80000000) != 0;
                }
                if (entryId == 0x0200) filenameTableEntries++;
            }
        }

        uint pfsImageCount = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0x404, 4));
        ulong pfsImageOffset = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(0x410, 8));
        ulong pfsImageSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(0x418, 8));
        if (pfsImageCount > 0 &&
            (pfsImageSize == 0 || !RangeInsideFile(pfsImageOffset, pfsImageSize, fileLength)))
            throw new InvalidDataException("PS4 PKG PFS image range extends beyond the file or has an empty size.");

        ulong declaredPackageSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(0x430, 8));
        if (declaredPackageSize != 0 && declaredPackageSize != fileLength)
            throw new InvalidDataException("PS4 PKG declared package size does not match the actual file length.");

        if (contentId.Any(ch => ch != '\0' && ch != ' ' && (ch < 0x21 || ch > 0x7E)))
            throw new InvalidDataException("PS4 PKG content ID contains non-printable ASCII bytes.");

        IReadOnlyList<string> embeddedSfoNotes = Array.Empty<string>();
        if (paramSfoEntries == 1)
        {
            if (paramSfoEncrypted)
            {
                embeddedSfoNotes = ["PARAM.SFO entry is encrypted; metadata values were not decoded."];
            }
            else
            {
                if (paramSfoSize == 0)
                    throw new InvalidDataException("PS4 PKG PARAM.SFO entry has an empty payload.");
                embeddedSfoNotes = ValidateSfo(stream, paramSfoOffset, paramSfoSize);
            }
        }

        var resultNotes = new List<string>
        {
            $"PS4 PKG header magic verified; package type 0x{packageType:X8}; files {fileCount}; table entries {entryCount}.",
            $"Entry table offset: 0x{tableOffset:X}; body range: 0x{bodyOffset:X}+0x{bodySize:X}; content range: 0x{contentOffset:X}+0x{contentSize:X}.",
            $"Content ID: {(string.IsNullOrWhiteSpace(contentId) ? "(not declared)" : contentId)}; PFS images: {pfsImageCount}; PARAM.SFO entries: {paramSfoEntries}; filename-table entries: {filenameTableEntries}.",
            $"PKG entries: {plaintextEntries} plaintext, {encryptedEntries} encrypted; encryption key slots: {(encryptionKeySlots.Count == 0 ? "(none)" : string.Join(", ", encryptionKeySlots.Select(pair => $"{pair.Key}:{pair.Value}")))}.",
            $"Summed PKG entry payload bytes: {totalEntryPayloadBytes}.",
            "Header, entry-table bounds and declared body/content/PFS ranges were checked; entry decryption, PFS decryption, signature verification and extraction were not performed."
        };
        resultNotes.AddRange(embeddedSfoNotes.Select(note => "Embedded PARAM.SFO: " + note));
        return resultNotes;
    }

    private static bool HasElfMagic(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 4)
            return false;
        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);
        return magic.SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
    }

    private static bool HasSelfMagic(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 4)
            return false;
        Span<byte> magic = stackalloc byte[4];
        stream.ReadExactly(magic);
        return magic.SequenceEqual(new byte[] { 0x4F, 0x15, 0x3D, 0x1D });
    }

    private static string InspectEmbeddedElfHeader(FileStream stream, long offset, long headerEnd)
    {
        if (offset < 0 || offset > headerEnd - 16)
            throw new InvalidDataException("SELF embedded ELF identification header is outside the declared SELF header.");

        Span<byte> identification = stackalloc byte[16];
        stream.Position = offset;
        stream.ReadExactly(identification);
        if (!identification[..4].SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }))
            throw new InvalidDataException("SELF segment table is not followed by an embedded ELF header.");

        bool is64Bit = identification[4] switch
        {
            1 => false,
            2 => true,
            _ => throw new NotSupportedException("SELF embedded ELF class is not supported.")
        };
        bool littleEndian = identification[5] switch
        {
            1 => true,
            2 => false,
            _ => throw new NotSupportedException("SELF embedded ELF byte order is not supported.")
        };
        if (identification[6] != 1)
            throw new InvalidDataException("SELF embedded ELF identification version is invalid.");

        int elfHeaderSize = is64Bit ? 64 : 52;
        if (offset > headerEnd - elfHeaderSize)
            throw new InvalidDataException("SELF embedded ELF header extends beyond the declared SELF header.");

        byte[] header = new byte[elfHeaderSize];
        stream.Position = offset;
        stream.ReadExactly(header);

        ushort Read16(int position)
        {
            ReadOnlySpan<byte> value = header.AsSpan(position, 2);
            return littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(value)
                : BinaryPrimitives.ReadUInt16BigEndian(value);
        }
        uint Read32(int position)
        {
            ReadOnlySpan<byte> value = header.AsSpan(position, 4);
            return littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(value)
                : BinaryPrimitives.ReadUInt32BigEndian(value);
        }
        ulong Read64(int position)
        {
            ReadOnlySpan<byte> value = header.AsSpan(position, 8);
            return littleEndian
                ? BinaryPrimitives.ReadUInt64LittleEndian(value)
                : BinaryPrimitives.ReadUInt64BigEndian(value);
        }

        ulong programOffset = is64Bit ? Read64(32) : Read32(28);
        ulong sectionOffset = is64Bit ? Read64(40) : Read32(32);
        ushort declaredHeaderSize = Read16(is64Bit ? 52 : 40);
        ushort programEntrySize = Read16(is64Bit ? 54 : 42);
        ushort programCount = Read16(is64Bit ? 56 : 44);
        ushort sectionEntrySize = Read16(is64Bit ? 58 : 46);
        ushort sectionCount = Read16(is64Bit ? 60 : 48);

        if (Read32(20) != 1 || declaredHeaderSize != elfHeaderSize)
            throw new InvalidDataException("SELF embedded ELF header size or version is invalid.");
        if (programCount == ushort.MaxValue || (sectionCount == 0 && sectionOffset != 0))
            throw new NotSupportedException("SELF embedded ELF extended table numbering is not supported.");

        if (programCount > 0)
        {
            int minimumProgramEntrySize = is64Bit ? 56 : 32;
            if (programEntrySize < minimumProgramEntrySize || programOffset < (ulong)elfHeaderSize ||
                checked((ulong)offset + programOffset + (ulong)programEntrySize * programCount) > (ulong)headerEnd)
                throw new InvalidDataException("SELF embedded ELF program-header table extends beyond the declared SELF header.");
        }
        if (sectionCount > 0)
        {
            int minimumSectionEntrySize = is64Bit ? 64 : 40;
            if (sectionEntrySize < minimumSectionEntrySize || sectionOffset < (ulong)elfHeaderSize ||
                checked((ulong)offset + sectionOffset + (ulong)sectionEntrySize * sectionCount) > (ulong)headerEnd)
                throw new InvalidDataException("SELF embedded ELF section-header table extends beyond the declared SELF header.");
        }

        return $"Embedded ELF{(is64Bit ? "64" : "32")} {(littleEndian ? "little-endian" : "big-endian")} header inspected; program headers: {programCount}; section headers: {sectionCount}.";
    }

    private static IReadOnlyList<string> ValidateSelfHeader(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const int minimumHeaderSize = 0x20;
        const int segmentEntrySize = 0x20;
        const int maximumSegments = 4096;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < minimumHeaderSize)
            throw new InvalidDataException("SELF file is shorter than its 0x20-byte header.");

        Span<byte> header = stackalloc byte[minimumHeaderSize];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual(new byte[] { 0x4F, 0x15, 0x3D, 0x1D }))
            throw new InvalidDataException("PS4 SELF magic is invalid; expected 4F 15 3D 1D.");

        byte contentType = header[8];
        byte programType = header[9];
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(header[12..14]);
        ushort signatureSize = BinaryPrimitives.ReadUInt16LittleEndian(header[14..16]);
        ulong declaredFileSize = BinaryPrimitives.ReadUInt64LittleEndian(header[16..24]);
        ushort segmentCount = BinaryPrimitives.ReadUInt16LittleEndian(header[24..26]);

        if (declaredFileSize < minimumHeaderSize || declaredFileSize != (ulong)stream.Length)
            throw new InvalidDataException("SELF declared file size does not match the actual file length.");
        if (headerSize < minimumHeaderSize || headerSize > stream.Length ||
            signatureSize > stream.Length - headerSize)
            throw new InvalidDataException("SELF header or metadata region extends beyond the file.");
        ulong segmentDataStart = checked((ulong)headerSize + signatureSize);
        if (segmentDataStart > declaredFileSize)
            throw new InvalidDataException("SELF segment data begins beyond the declared file size.");
        if (segmentCount == 0 || segmentCount > maximumSegments)
            throw new InvalidDataException("SELF segment count is zero or exceeds the 4,096-segment inspection limit.");

        long segmentTableEnd = checked(minimumHeaderSize + (long)segmentCount * segmentEntrySize);
        if (segmentTableEnd > headerSize || segmentTableEnd > stream.Length)
            throw new InvalidDataException("SELF segment table extends beyond the declared header.");

        string embeddedElfDescription = InspectEmbeddedElfHeader(stream, segmentTableEnd, headerSize);
        byte[] segment = new byte[segmentEntrySize];
        int encryptedSegments = 0;
        int compressedSegments = 0;
        int signedSegments = 0;
        int blockedSegments = 0;
        var segmentRanges = new List<(ulong Start, ulong End, int Index)>();

        for (int index = 0; index < segmentCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = minimumHeaderSize + (long)index * segmentEntrySize;
            stream.ReadExactly(segment);

            ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(segment.AsSpan(0, 8));
            ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(segment.AsSpan(8, 8));
            ulong storedSize = BinaryPrimitives.ReadUInt64LittleEndian(segment.AsSpan(16, 8));

            if (storedSize > 0)
            {
                if (offset < segmentDataStart || offset > declaredFileSize ||
                    storedSize > declaredFileSize - offset)
                    throw new InvalidDataException($"SELF segment {index} has a stored payload range outside the declared file.");
                segmentRanges.Add((offset, offset + storedSize, index));
            }

            if ((flags & 0x2) != 0) encryptedSegments++;
            if ((flags & 0x8) != 0) compressedSegments++;
            if ((flags & 0x4) != 0) signedSegments++;
            if ((flags & 0x800) != 0) blockedSegments++;
        }

        segmentRanges.Sort((left, right) => left.Start.CompareTo(right.Start));
        for (int index = 1; index < segmentRanges.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (segmentRanges[index].Start < segmentRanges[index - 1].End)
                throw new InvalidDataException($"SELF segments {segmentRanges[index - 1].Index} and {segmentRanges[index].Index} have overlapping stored payload ranges.");
        }

        return
        [
            $"PS4 SELF header: {headerSize} bytes; metadata size: {signatureSize} bytes; declared file size: {declaredFileSize} bytes; content type: {contentType}; program type: 0x{programType:X2}.",
            $"Segments: {segmentCount}; encrypted: {encryptedSegments}; compressed: {compressedSegments}; signed: {signedSegments}; blocked: {blockedSegments}.",
            embeddedElfDescription,
            "SELF header, segment table and stored payload ranges were structurally checked. Cryptographic signatures, decryption keys, decompression and embedded ELF contents were not validated."
        ];
    }

    private static IReadOnlyList<string> ValidateElfHeader(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 16)
            throw new InvalidDataException("ELF file is shorter than its 16-byte identification header.");

        Span<byte> identification = stackalloc byte[16];
        stream.ReadExactly(identification);
        if (!identification[..4].SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }))
            throw new InvalidDataException("ELF magic is invalid.");
        if (identification[6] != 1)
            throw new NotSupportedException("ELF identification version is not supported.");

        bool is64Bit = identification[4] switch
        {
            1 => false,
            2 => true,
            _ => throw new NotSupportedException("ELF class must be 32-bit or 64-bit.")
        };
        bool littleEndian = identification[5] switch
        {
            1 => true,
            2 => false,
            _ => throw new NotSupportedException("ELF byte order must be little-endian or big-endian.")
        };

        int headerSize = is64Bit ? 64 : 52;
        if (stream.Length < headerSize)
            throw new InvalidDataException($"ELF{(is64Bit ? "64" : "32")} header is truncated.");

        byte[] header = new byte[headerSize];
        stream.Position = 0;
        stream.ReadExactly(header);

        ushort Read16(int offset)
        {
            ReadOnlySpan<byte> value = header.AsSpan(offset, 2);
            return littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(value)
                : BinaryPrimitives.ReadUInt16BigEndian(value);
        }
        uint Read32(int offset)
        {
            ReadOnlySpan<byte> value = header.AsSpan(offset, 4);
            return littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(value)
                : BinaryPrimitives.ReadUInt32BigEndian(value);
        }
        ulong Read64(int offset)
        {
            ReadOnlySpan<byte> value = header.AsSpan(offset, 8);
            return littleEndian
                ? BinaryPrimitives.ReadUInt64LittleEndian(value)
                : BinaryPrimitives.ReadUInt64BigEndian(value);
        }

        ushort objectType = Read16(16);
        ushort machine = Read16(18);
        ulong entryPoint = is64Bit ? Read64(24) : Read32(24);
        string objectTypeName = objectType switch
        {
            0 => "ET_NONE",
            1 => "ET_REL",
            2 => "ET_EXEC",
            3 => "ET_DYN",
            4 => "ET_CORE",
            0xFE00 => "ET_SCE_EXEC",
            0xFE0C => "ET_SCE_STUBLIB",
            0xFE10 => "ET_SCE_DYNEXEC",
            0xFE18 => "ET_SCE_DYNAMIC",
            _ => $"unknown ELF type 0x{objectType:X4}"
        };
        string machineName = machine switch
        {
            3 => "x86",
            8 => "MIPS",
            20 => "PowerPC",
            21 => "PowerPC64",
            40 => "ARM",
            62 => "x86-64",
            183 => "AArch64",
            _ => $"machine 0x{machine:X4}"
        };
        if (Read32(20) != 1)
            throw new InvalidDataException("ELF header version is invalid.");

        int programOffsetField = is64Bit ? 32 : 28;
        int sectionOffsetField = is64Bit ? 40 : 32;
        int headerSizeField = is64Bit ? 52 : 40;
        int programEntrySizeField = is64Bit ? 54 : 42;
        int programCountField = is64Bit ? 56 : 44;
        int sectionEntrySizeField = is64Bit ? 58 : 46;
        int sectionCountField = is64Bit ? 60 : 48;

        ulong programOffset = is64Bit ? Read64(programOffsetField) : Read32(programOffsetField);
        ulong sectionOffset = is64Bit ? Read64(sectionOffsetField) : Read32(sectionOffsetField);
        ushort declaredHeaderSize = Read16(headerSizeField);
        ushort programEntrySize = Read16(programEntrySizeField);
        ushort programCount = Read16(programCountField);
        ushort sectionEntrySize = Read16(sectionEntrySizeField);
        ushort sectionCount = Read16(sectionCountField);
        ushort sectionStringIndex = Read16(is64Bit ? 62 : 50);

        if (declaredHeaderSize != headerSize)
            throw new InvalidDataException("ELF e_ehsize does not match its declared class.");

        if (programCount == ushort.MaxValue || sectionStringIndex == ushort.MaxValue ||
            (sectionCount == 0 && sectionOffset != 0))
            throw new NotSupportedException("ELF extended program/section numbering is not supported.");
        if (programCount == 0 && programOffset != 0)
            throw new InvalidDataException("ELF declares a program-header offset without any program headers.");
        if (sectionCount == 0 && sectionStringIndex != 0)
            throw new InvalidDataException("ELF declares a section-name string-table index without section headers.");
        if (sectionCount > 0 && sectionStringIndex != 0 && sectionStringIndex >= sectionCount)
            throw new InvalidDataException("ELF section-name string-table index is outside the section-header table.");
        int loadableSegmentCount = 0;
        int zeroFileSizeSegmentCount = 0;
        bool entryPointInExecutableLoadSegment = false;
        if (programCount > 0)
        {
            int minimumEntrySize = is64Bit ? 56 : 32;
            if (programOffset < (ulong)headerSize || programEntrySize < minimumEntrySize)
                throw new InvalidDataException("ELF program-header offset or entry size is invalid.");
            ulong programEnd = checked(programOffset + (ulong)programEntrySize * programCount);
            if (programEnd > (ulong)stream.Length)
                throw new InvalidDataException("ELF program-header table extends beyond the file.");

            byte[] programHeader = new byte[minimumEntrySize];
            for (int index = 0; index < programCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stream.Position = checked((long)programOffset + (long)index * programEntrySize);
                stream.ReadExactly(programHeader);

                uint segmentType = littleEndian
                    ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(0, 4))
                    : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(0, 4));
                uint segmentFlags = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(4, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(4, 4)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(24, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(24, 4)));
                ulong fileOffset = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(8, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(8, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(4, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(4, 4)));
                ulong fileSize = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(32, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(32, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(16, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(16, 4)));
                ulong virtualAddress = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(16, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(16, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(8, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(8, 4)));
                ulong memorySize = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(40, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(40, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(20, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(20, 4)));
                ulong alignment = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(48, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(48, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(28, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(28, 4)));

                if (fileSize > memorySize)
                    throw new InvalidDataException($"ELF program header {index} has p_filesz greater than p_memsz.");
                if (segmentType == 1 && memorySize > 0)
                {
                    ulong addressSpaceLimit = is64Bit ? ulong.MaxValue : 1UL << 32;
                    if (virtualAddress >= addressSpaceLimit ||
                        memorySize > addressSpaceLimit - virtualAddress)
                        throw new InvalidDataException($"ELF PT_LOAD program header {index} virtual memory range exceeds the ELF address space.");
                }
                if (fileSize > 0 &&
                    (fileOffset > (ulong)stream.Length || fileSize > (ulong)stream.Length - fileOffset))
                    throw new InvalidDataException($"ELF program header {index} file-backed segment extends beyond the file.");
                if (alignment > 1 &&
                    ((alignment & (alignment - 1)) != 0 || fileOffset % alignment !=
                        (is64Bit
                            ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(programHeader.AsSpan(16, 8)) : BinaryPrimitives.ReadUInt64BigEndian(programHeader.AsSpan(16, 8)))
                            : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(programHeader.AsSpan(8, 4)) : BinaryPrimitives.ReadUInt32BigEndian(programHeader.AsSpan(8, 4)))) % alignment))
                    throw new InvalidDataException($"ELF program header {index} has invalid p_align or incongruent file and virtual addresses.");

                if (segmentType == 1)
                {
                    loadableSegmentCount++;
                    if ((segmentFlags & 0x1) != 0 && entryPoint >= virtualAddress &&
                        entryPoint - virtualAddress < memorySize)
                        entryPointInExecutableLoadSegment = true;
                }
                if (fileSize == 0) zeroFileSizeSegmentCount++;
            }

            if (objectType is 2 or 3 or 0xFE00 or 0xFE10 && entryPoint != 0 && !entryPointInExecutableLoadSegment)
                throw new InvalidDataException("ELF entry point is not contained in an executable PT_LOAD segment.");
        }

        if (sectionCount == 0 && sectionOffset != 0)
            throw new NotSupportedException("ELF extended section-header numbering is not supported.");
        if (sectionCount > 0)
        {
            int minimumEntrySize = is64Bit ? 64 : 40;
            if (sectionOffset < (ulong)headerSize || sectionEntrySize < minimumEntrySize)
                throw new InvalidDataException("ELF section-header offset or entry size is invalid.");
            ulong sectionEnd = checked(sectionOffset + (ulong)sectionEntrySize * sectionCount);
            if (sectionEnd > (ulong)stream.Length)
                throw new InvalidDataException("ELF section-header table extends beyond the file.");

            int minimumSectionSize = is64Bit ? 64 : 40;
            byte[] sectionHeader = new byte[minimumSectionSize];
            var sectionNameOffsets = new List<uint>(sectionCount);
            for (int index = 0; index < sectionCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long sectionHeaderOffset = checked((long)sectionOffset + (long)index * sectionEntrySize);
                stream.Position = sectionHeaderOffset;
                stream.ReadExactly(sectionHeader);

                uint sectionNameOffset = littleEndian
                    ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(0, 4))
                    : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(0, 4));
                sectionNameOffsets.Add(sectionNameOffset);
                uint sectionType = littleEndian
                    ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(4, 4))
                    : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(4, 4));
                ulong sectionFileOffset = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader.AsSpan(24, 8)) : BinaryPrimitives.ReadUInt64BigEndian(sectionHeader.AsSpan(24, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(16, 4)) : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(16, 4)));
                ulong sectionSize = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader.AsSpan(32, 8)) : BinaryPrimitives.ReadUInt64BigEndian(sectionHeader.AsSpan(32, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(20, 4)) : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(20, 4)));
                ulong sectionAlignment = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader.AsSpan(48, 8)) : BinaryPrimitives.ReadUInt64BigEndian(sectionHeader.AsSpan(48, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(32, 4)) : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(32, 4)));

                if (sectionAlignment > 1 && (sectionAlignment & (sectionAlignment - 1)) != 0)
                    throw new InvalidDataException($"ELF section header {index} has a non-power-of-two sh_addralign value.");
                // SHT_NOBITS occupies memory but has no bytes in the file.
                if (sectionType != 8 && sectionSize > 0 &&
                    (sectionFileOffset > (ulong)stream.Length ||
                     sectionSize > (ulong)stream.Length - sectionFileOffset))
                    throw new InvalidDataException($"ELF section header {index} file-backed range extends beyond the file.");
            }

            if (sectionStringIndex != 0)
            {
                long stringSectionHeader = checked((long)sectionOffset + (long)sectionStringIndex * sectionEntrySize);
                Span<byte> sectionTypeBytes = stackalloc byte[4];
                stream.Position = stringSectionHeader + 4;
                stream.ReadExactly(sectionTypeBytes);
                uint stringSectionType = littleEndian
                    ? BinaryPrimitives.ReadUInt32LittleEndian(sectionTypeBytes)
                    : BinaryPrimitives.ReadUInt32BigEndian(sectionTypeBytes);
                if (stringSectionType != 3)
                    throw new InvalidDataException("ELF section-name string-table index does not reference an SHT_STRTAB section.");

                stream.Position = stringSectionHeader;
                stream.ReadExactly(sectionHeader);
                ulong stringTableOffset = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader.AsSpan(24, 8)) : BinaryPrimitives.ReadUInt64BigEndian(sectionHeader.AsSpan(24, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(16, 4)) : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(16, 4)));
                ulong stringTableSize = is64Bit
                    ? (littleEndian ? BinaryPrimitives.ReadUInt64LittleEndian(sectionHeader.AsSpan(32, 8)) : BinaryPrimitives.ReadUInt64BigEndian(sectionHeader.AsSpan(32, 8)))
                    : (littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(sectionHeader.AsSpan(20, 4)) : BinaryPrimitives.ReadUInt32BigEndian(sectionHeader.AsSpan(20, 4)));

                for (int index = 0; index < sectionNameOffsets.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    uint nameOffset = sectionNameOffsets[index];
                    if ((ulong)nameOffset >= stringTableSize && nameOffset != 0)
                        throw new InvalidDataException(
                            $"ELF section header {index} name offset is outside the section-name string table.");
                }

                if (stringTableSize == 0)
                    throw new InvalidDataException("ELF section-name string table is empty.");

                stream.Position = checked((long)stringTableOffset);
                if (stream.ReadByte() != 0)
                    throw new InvalidDataException("ELF section-name string table does not begin with the required empty string.");

                uint maximumNameOffset = sectionNameOffsets.Count == 0
                    ? 0
                    : sectionNameOffsets.Max();
                if (maximumNameOffset > 0)
                {
                    stream.Position = checked((long)(stringTableOffset + maximumNameOffset));
                    ulong remaining = stringTableSize - maximumNameOffset;
                    byte[] stringScanBuffer = new byte[8192];
                    bool foundTerminator = false;
                    while (remaining > 0 && !foundTerminator)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int bytesToRead = (int)Math.Min((ulong)stringScanBuffer.Length, remaining);
                        int bytesRead = stream.Read(stringScanBuffer, 0, bytesToRead);
                        if (bytesRead == 0)
                            throw new EndOfStreamException("ELF section-name string table ended unexpectedly.");
                        foundTerminator = Array.IndexOf(stringScanBuffer, (byte)0, 0, bytesRead) >= 0;
                        remaining -= (uint)bytesRead;
                    }

                    if (!foundTerminator)
                        throw new InvalidDataException("ELF section name is not NUL-terminated within the section-name string table.");
                }
            }
        }

        return
        [
            $"ELF{(is64Bit ? "64" : "32")} {(littleEndian ? "little-endian" : "big-endian")}; {objectTypeName}; {machineName}.",
            $"Entry point: 0x{entryPoint:X}; executable PT_LOAD mapping: {(entryPointInExecutableLoadSegment ? "found" : "not found or not applicable")}.",
            $"Program headers: {programCount} ({loadableSegmentCount} PT_LOAD); zero-file-size segments: {zeroFileSizeSegmentCount}; section headers: {sectionCount}.",
            "ELF header, program/section table bounds and program-header file ranges were inspected; executable contents, relocations, PS4 SELF signatures and runtime behavior were not validated."
        ];
    }

    private static IReadOnlyList<string> ValidateSfo(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ValidateSfo(stream, 0, stream.Length);
    }

    private static IReadOnlyList<string> ValidateSfo(Stream stream, long baseOffset, long length)
    {
        const int headerLength = 20;
        const int entryLength = 16;
        const long maximumLength = 16L * 1024 * 1024;
        var notes = new List<string>();
        long endOffset = checked(baseOffset + length);

        if (baseOffset < 0 || length < headerLength || length > maximumLength ||
            endOffset > stream.Length)
            throw new InvalidDataException("SFO data length is outside the supported structural inspection range.");

        Span<byte> header = stackalloc byte[headerLength];
        stream.Position = baseOffset;
        stream.ReadExactly(header);
        if (header[0] != 0 || header[1] != (byte)'P' ||
            header[2] != (byte)'S' || header[3] != (byte)'F')
            throw new InvalidDataException("SFO magic is invalid; expected the 00 50 53 46 signature.");

        uint keyTableOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        uint dataTableOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);
        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]);
        long indexEnd = checked(headerLength + (long)entryCount * entryLength);

        if (entryCount > 65536 ||
            indexEnd > length ||
            keyTableOffset < indexEnd ||
            keyTableOffset >= dataTableOffset ||
            dataTableOffset > length)
            throw new InvalidDataException("SFO index count or key/data table offsets are invalid.");

        byte[] entry = new byte[entryLength];
        var displayableKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TITLE", "TITLE_ID", "CATEGORY", "APP_VER", "VERSION", "SYSTEM_VER", "CONTENT_ID"
        };
        var encounteredKeys = new HashSet<string>(StringComparer.Ordinal);

        for (uint i = 0; i < entryCount; i++)
        {
            long entryOffset = checked(baseOffset + headerLength + (long)i * entryLength);
            stream.Position = entryOffset;
            stream.ReadExactly(entry);

            ushort keyOffset = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(0, 2));
            ushort format = BinaryPrimitives.ReadUInt16LittleEndian(entry.AsSpan(2, 2));
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(4, 4));
            uint dataMaximumLength = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8, 4));
            uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(12, 4));

            long keyPosition = checked(baseOffset + keyTableOffset + keyOffset);
            if (keyPosition >= baseOffset + dataTableOffset)
                throw new InvalidDataException("SFO entry " + i + " has a key offset outside the key table.");

            stream.Position = keyPosition;
            var keyBytes = new List<byte>(32);
            bool keyTerminated = false;
            for (int keyLength = 0; keyLength < 256 && stream.Position < baseOffset + dataTableOffset; keyLength++)
            {
                int value = stream.ReadByte();
                if (value < 0) break;
                if (value == 0) { keyTerminated = true; break; }
                keyBytes.Add((byte)value);
            }
            if (!keyTerminated)
                throw new InvalidDataException("SFO entry " + i + " has an unterminated or oversized key name.");

            string key = new UTF8Encoding(false, true).GetString(keyBytes.ToArray());
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidDataException("SFO entry " + i + " has an empty key name.");
            if (!encounteredKeys.Add(key))
                throw new InvalidDataException("SFO contains a duplicate key name: " + key + ".");
            long dataStart = checked(baseOffset + dataTableOffset + dataOffset);
            long dataEnd = checked(dataStart + dataMaximumLength);
            if (dataLength > dataMaximumLength || dataStart < baseOffset + dataTableOffset || dataEnd > endOffset)
                throw new InvalidDataException("SFO entry " + i + " has invalid data length or an out-of-range data block.");

            if (format is not (0x0004 or 0x0204 or 0x0404))
                throw new InvalidDataException("SFO entry " + i + " uses an unsupported data format 0x" + format.ToString("X4") + ".");
            if (format == 0x0404 && (dataLength != 4 || dataMaximumLength < 4))
                throw new InvalidDataException("SFO entry " + i + " has an invalid 32-bit integer data length.");

            if (format == 0x0204)
            {
                // PSF string values include one terminal NUL. Validate every
                // string field, including keys not surfaced in the report.
                if (dataLength == 0)
                    throw new InvalidDataException("SFO entry " + i + " has an empty string payload without a terminator.");

                byte[] valueBytes = new byte[checked((int)dataLength)];
                stream.Position = dataStart;
                stream.ReadExactly(valueBytes);
                if (valueBytes[^1] != 0)
                    throw new InvalidDataException("SFO entry " + i + " has a string value without a terminal NUL byte.");
                if (Array.IndexOf(valueBytes, (byte)0, 0, valueBytes.Length - 1) >= 0)
                    throw new InvalidDataException("SFO entry " + i + " has an embedded NUL byte before its string terminator.");

                string decodedValue = new UTF8Encoding(false, true)
                    .GetString(valueBytes, 0, valueBytes.Length - 1);

                if (displayableKeys.Contains(key))
                {
                    string value = decodedValue.TrimEnd(' ', '\t', '\r', '\n');
                    if (!string.IsNullOrWhiteSpace(value))
                        notes.Add(key + ": " + value);
                }
            }
        }

        notes.Insert(0,
            "Valid PSF header and " + entryCount + " bounded index entr" +
            (entryCount == 1 ? "y" : "ies") +
            "; values are inventoried structurally, not interpreted as proof of game compatibility.");
        return notes;
    }

    private static void AnalyzeGameManifest(
        string root,
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string manifestPath = Path.Combine(root, "game.json");

        if (!File.Exists(manifestPath))
            return;

        try
        {
            // Never read a manifest that is itself a symbolic link.
            if ((File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            {
                Add(
                    report,
                    "Critical",
                    "Unsafe game manifest",
                    "game.json",
                    "The manifest is a symbolic link or reparse point.",
                    "Replace it with a regular game.json file inside the project directory.");

                return;
            }

            using var manifestStream = new FileStream(
                manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (manifestStream.Length > 2 * 1024 * 1024)
            {
                Add(
                    report,
                    "Warning",
                    "Game manifest too large",
                    "game.json",
                    "The manifest exceeds the 2 MB inspection limit.",
                    "Keep the manifest concise and move large data into separate files.");

                return;
            }

            using var manifestReader = new StreamReader(
                manifestStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using JsonDocument document = JsonDocument.Parse(manifestReader.ReadToEnd());
            JsonElement data = document.RootElement;

            if (data.ValueKind != JsonValueKind.Object)
            {
                Add(
                    report,
                    "Warning",
                    "Invalid game manifest structure",
                    "game.json",
                    "The JSON root must be an object.",
                    "Use an object containing gameName, platform and assets properties.");

                return;
            }

            if (!TryGetManifestProperty(data, "gameName", out JsonElement gameName) ||
                gameName.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(gameName.GetString()))
            {
                Add(
                    report,
                    "Warning",
                    "Missing game name",
                    "game.json",
                    "The manifest must contain a non-empty gameName string.",
                    "Add a descriptive gameName property.");
            }

            if (!TryGetManifestProperty(data, "platform", out JsonElement platform) ||
                platform.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(platform.GetString()))
            {
                Add(
                    report,
                    "Warning",
                    "Missing platform metadata",
                    "game.json",
                    "The manifest must contain a non-empty platform string.",
                    "Identify the source or intended platform. This does not prove compatibility.");
            }

            if (!TryGetManifestProperty(data, "assets", out JsonElement assets) ||
                assets.ValueKind != JsonValueKind.Array)
            {
                Add(
                    report,
                    "Warning",
                    "Invalid asset manifest",
                    "game.json",
                    "The manifest must contain an assets array of relative file paths.",
                    "Add an assets array containing the project files this manifest tracks.");

                return;
            }

            if (assets.GetArrayLength() == 0)
            {
                Add(
                    report,
                    "Warning",
                    "Empty asset manifest",
                    "game.json",
                    "The assets array contains no entries.",
                    "Add the project files that should be tracked.");

                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (JsonElement entry in assets.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (entry.ValueKind != JsonValueKind.String)
                {
                    Add(
                        report,
                        "Warning",
                        "Invalid manifest asset entry",
                        "game.json",
                        "Every assets entry must be a string containing a relative file path.",
                        "Replace this entry with a relative path such as Models/DemoCube.obj.");

                    continue;
                }

                string reference = entry.GetString()?.Trim() ?? "";

                if (string.IsNullOrWhiteSpace(reference))
                {
                    Add(
                        report,
                        "Warning",
                        "Empty manifest asset entry",
                        "game.json",
                        "The assets array contains an empty path.",
                        "Remove the empty entry or replace it with a valid relative path.");

                    continue;
                }

                string normalized = reference
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);

                if (!seen.Add(normalized))
                {
                    Add(
                        report,
                        "Info",
                        "Duplicate manifest asset entry",
                        "game.json",
                        $"The asset '{reference}' is listed more than once.",
                        "Keep each asset path only once in the assets array.");

                    continue;
                }

                if (Path.IsPathRooted(normalized) ||
                    !TryResolveInsideRoot(root, normalized, out string resolved))
                {
                    Add(
                        report,
                        "Critical",
                        "Unsafe manifest asset path",
                        "game.json",
                        $"The asset path '{reference}' is absolute, invalid or escapes the project directory.",
                        "Use a safe project-relative path inside the project folder.");

                    continue;
                }

                string resolvedRelative = Path.GetRelativePath(root, resolved)
                    .Replace('\\', '/');

                var exactMatches = files.Where(file =>
                    string.Equals(
                        Path.GetRelativePath(root, file.FullPath).Replace('\\', '/'),
                        resolvedRelative,
                        StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(file.FullPath)).ToList();

                if (exactMatches.Count == 1)
                    continue;

                bool filenameOnly = string.IsNullOrEmpty(Path.GetDirectoryName(normalized));
                string filename = Path.GetFileName(normalized);

                var filenameMatches = filenameOnly
                    ? files.Where(file =>
                        string.Equals(
                            Path.GetFileName(file.Record.RelativePath),
                            filename,
                            StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(file.FullPath)).ToList()
                    : new List<(FileRecord Record, string FullPath)>();

                if (filenameMatches.Count == 1)
                    continue;

                if (filenameMatches.Count > 1)
                {
                    Add(
                        report,
                        "Warning",
                        "Ambiguous manifest asset reference",
                        "game.json",
                        $"The filename '{reference}' matches multiple project files.",
                        "Use the complete relative path, including its subfolder.");
                }
                else
                {
                    Add(
                        report,
                        "Warning",
                        "Missing manifest asset",
                        "game.json",
                        $"The listed asset '{reference}' could not be found in the scanned project.",
                        "Restore the asset or correct its path in game.json.");
                }
            }
        }
        catch (JsonException ex)
        {
            Add(
                report,
                "Critical",
                "Invalid game manifest JSON",
                "game.json",
                $"The manifest could not be parsed: {ex.Message}",
                "Correct the JSON syntax, then run validation again.");
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Add(
                report,
                "Warning",
                "Game manifest inspection failed",
                "game.json",
                ex.Message,
                "Check the manifest permissions and contents, then rescan.");
        }
    }

    private static bool TryGetManifestProperty(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private void AnalyzeModels(
        string root,
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CompatibilityProfile profile,
        CancellationToken ct)
    {
        var objs = files
            .Where(x => x.Record.Extension.Equals(".obj", StringComparison.OrdinalIgnoreCase))
            .ToList();

        report.ObjModelCount = objs.Count;

        foreach (var item in objs)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (!File.Exists(item.FullPath))
                    continue;

                ObjInspectionReport r = _objInspector.Inspect(item.FullPath, ct);
                MeshQualityResult quality = _meshQualityAnalyzer.Analyze(item.FullPath, ct);
                MeshTopologyResult topology = _topologyAnalyzer.Analyze(item.FullPath, ct);
                report.TotalDuplicatePositions += quality.DuplicatePositionCount;
                report.TotalDegenerateTriangles += quality.DegenerateTriangleCount;
                report.TotalInconsistentWindingEdges += quality.InconsistentWindingEdgeCount;

                report.TotalVertices += r.VertexCount;
                report.TotalFaces += r.FaceCount;
                report.TotalTriangles += topology.TriangleCount;
                report.InvalidFaces += Math.Max(r.InvalidFaceCount, topology.InvalidFaceCount) +
                    topology.InvalidPolygonCount;

                string status =
                    !r.HasBounds || r.FaceCount == 0 || r.InvalidFaceCount > 0 ||
                    topology.InvalidFaceCount > 0 || topology.InvalidPolygonCount > 0
                        ? "Invalid"
                        : topology.DegenerateTriangleCount > 0 ||
                          r.MissingUvReferenceCount > 0 ||
                          r.InvalidUvReferenceCount > 0 ||
                          r.MissingNormalReferenceCount > 0 ||
                          r.InvalidNormalReferenceCount > 0
                            ? "Needs preparation"
                            : "Valid";

                if (status == "Valid")
                    report.ValidObjModelCount++;

                var asset = new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "OBJ model",
                    StructuralStatus = status,
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    VertexCount = r.VertexCount,
                    FaceCount = r.FaceCount,
                    TriangleCount = topology.TriangleCount,
                    UniquePositionCount = quality.UniquePositionCount,
                    DuplicatePositionCount = quality.DuplicatePositionCount,
                    DegenerateTriangleCount = quality.DegenerateTriangleCount,
                    InconsistentWindingEdgeCount = quality.InconsistentWindingEdgeCount,
                    MissingUvReferences = r.MissingUvReferenceCount,
                    InvalidUvReferences = r.InvalidUvReferenceCount,
                    MissingNormalReferences = r.MissingNormalReferenceCount,
                    InvalidNormalReferences = r.InvalidNormalReferenceCount,
                    FanTriangulationStructurallyPossible = r.CanFanTriangulateStructurally &&
                        topology.InvalidFaceCount == 0 && topology.InvalidPolygonCount == 0,
                    Notes = r.Warnings.Concat(topology.Issues.Select(issue =>
                        $"{issue.Name}: {issue.Count} — {issue.Description}")).Distinct().ToList()
                };

                report.Assets.Add(asset);

                if (r.VertexCount == 0)
                {
                    Add(
                        report,
                        "Critical",
                        "Empty model",
                        item.Record.RelativePath,
                        "No valid vertices were found.",
                        "Repair or replace the model.");
                }

                if (r.FaceCount == 0)
                {
                    Add(
                        report,
                        "Critical",
                        "Model has no faces",
                        item.Record.RelativePath,
                        "The OBJ contains no polygon faces.",
                        "Check that the export contains mesh geometry.");
                }

                if (r.InvalidFaceCount > 0 || topology.InvalidFaceCount > 0)
                {
                    Add(
                        report,
                        Severity(profile, "InvalidGeometry", "Critical"),
                        "Invalid model geometry",
                        item.Record.RelativePath,
                        $"{Math.Max(r.InvalidFaceCount, topology.InvalidFaceCount)} invalid face reference(s) were found.",
                        "Repair vertex indices and malformed face definitions before preparation.");
                }

                if (r.MissingUvReferenceCount > 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Missing UV references",
                        item.Record.RelativePath,
                        $"{r.MissingUvReferenceCount} face corner(s) do not provide UV references.",
                        "Generate UV coordinates before applying texture-dependent materials.");
                }

                if (r.InvalidUvReferenceCount > 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Invalid UV references",
                        item.Record.RelativePath,
                        $"{r.InvalidUvReferenceCount} face corner(s) reference undefined or invalid UV entries.",
                        "Repair the vt declarations or face texture-coordinate indices.");
                }

                if (r.MissingNormalReferenceCount > 0)
                {
                    Add(
                        report,
                        "Info",
                        "Missing normal references",
                        item.Record.RelativePath,
                        $"{r.MissingNormalReferenceCount} face corner(s) do not provide normal references.",
                        "Recalculate/export normals or confirm the destination pipeline generates them.");
                }

                if (r.InvalidNormalReferenceCount > 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Invalid normal references",
                        item.Record.RelativePath,
                        $"{r.InvalidNormalReferenceCount} face corner(s) reference undefined or invalid normal entries.",
                        "Repair the vn declarations or face normal indices.");
                }

                if (quality.DuplicatePositionCount > 0)
                {
                    Add(
                        report,
                        "Info",
                        "Duplicate vertex positions",
                        item.Record.RelativePath,
                        $"{quality.DuplicatePositionCount:N0} vertex declaration(s) share a position within 0.000001 model units.",
                        "Review whether these vertices should be welded. Do not weld automatically because UV seams, hard edges and material boundaries may require separate vertices.");
                }

                if (quality.DegenerateTriangleCount > 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Degenerate triangles",
                        item.Record.RelativePath,
                        $"{quality.DegenerateTriangleCount:N0} fan-triangulated triangle(s) have effectively zero area.",
                        "Inspect the affected geometry in a modelling tool and remove collapsed or duplicate-corner faces. Fan triangulation may also expose invalid polygons.");
                }

                if (quality.InconsistentWindingEdgeCount > 0)
                {
                    Add(
                        report,
                        "Warning",
                        "Inconsistent face winding",
                        item.Record.RelativePath,
                        $"{quality.InconsistentWindingEdgeCount:N0} shared edge(s) are traversed in the same direction by exactly two adjacent faces. This can indicate flipped face winding.",
                        "Inspect adjacent faces and recalculate or correct normals/winding in a modelling tool. Open boundaries and edges shared by more than two faces are not counted by this check.");
                }

                if (topology.TriangleCount > profile.RecommendedMaxTrianglesPerModel)
                {
                    Add(
                        report,
                        "Warning",
                        "High model complexity",
                        item.Record.RelativePath,
                        $"{topology.TriangleCount:N0} triangulatable triangles exceed the profile recommendation of {profile.RecommendedMaxTrianglesPerModel:N0}.",
                        "Consider LODs, mesh splitting or simplification; this is a recommendation, not a hardware limit.");
                }

                if (topology.InvalidPolygonCount > 0)
                    Add(report, Severity(profile, "InvalidGeometry", "Critical"),
                        "Untriangulable OBJ polygons", item.Record.RelativePath,
                        $"{topology.InvalidPolygonCount} polygon(s) could not be safely triangulated (for example, non-planar, self-intersecting or degenerate polygons).",
                        "Repair these polygons in a modelling tool before preparing the mesh.");

                if (topology.NonManifoldEdgeCount > 0)
                    Add(report, "Warning", "Non-manifold mesh edges", item.Record.RelativePath,
                        $"{topology.NonManifoldEdgeCount} edge(s) are shared by more than two triangles.",
                        "Inspect the mesh for overlapping faces, internal geometry or non-manifold joins.");

                if (topology.BoundaryEdgeCount > 0)
                    Add(report, "Info", "Open mesh boundaries", item.Record.RelativePath,
                        $"{topology.BoundaryEdgeCount} edge(s) belong to only one triangle.",
                        "Review whether these open borders are intentional or indicate holes.");

                if (topology.DuplicateFaceCount > 0)
                    Add(report, "Warning", "Duplicate mesh faces", item.Record.RelativePath,
                        $"{topology.DuplicateFaceCount} duplicate triangle(s) use the same vertex indices.",
                        "Remove duplicate faces where they are not intentional.");

                if (topology.ZeroLengthEdgeCount > 0)
                    Add(report, "Warning", "Zero-length mesh edges", item.Record.RelativePath,
                        $"{topology.ZeroLengthEdgeCount} triangle edge(s) connect coincident positions.",
                        "Remove collapsed edges or degenerate geometry.");

                if (topology.IsolatedVertexCount > 0)
                    Add(report, "Info", "Unreferenced mesh vertices", item.Record.RelativePath,
                        $"{topology.IsolatedVertexCount} valid vertex declaration(s) are not referenced by any valid face.",
                        "Remove unused vertices if they are not needed by another downstream workflow.");

                if (r.MaximumPolygonVertices > 4)
                {
                    Add(
                        report,
                        "Info",
                        "Polygon triangulation required",
                        item.Record.RelativePath,
                        $"The model contains polygons up to {r.MaximumPolygonVertices} vertices.",
                        "Use OBJ preparation to fan-triangulate valid faces and visually review concave polygons.");
                }

                foreach (string warning in r.Warnings.Where(w =>
                             !w.Contains("No valid vertices", StringComparison.OrdinalIgnoreCase) &&
                             !w.Contains("No faces", StringComparison.OrdinalIgnoreCase) &&
                             !w.Contains("face corner(s) have missing UV references", StringComparison.OrdinalIgnoreCase) &&
                             !w.Contains("face corner(s) have invalid UV references", StringComparison.OrdinalIgnoreCase) &&
                             !w.Contains("face corner(s) have missing normal references", StringComparison.OrdinalIgnoreCase) &&
                             !w.Contains("face corner(s) have invalid normal references", StringComparison.OrdinalIgnoreCase)))
                {
                    Add(
                        report,
                        "Info",
                        "Model validation detail",
                        item.Record.RelativePath,
                        warning,
                        "Review the source line and repair if required.");
                }

                if (status == "Valid")
                {
                    Add(
                        report,
                        "Info",
                        "OBJ structurally valid",
                        item.Record.RelativePath,
                        $"Parsed {r.VertexCount:N0} vertices and {r.TriangleCount:N0} triangles; fan triangulation structurally possible: {r.CanFanTriangulateStructurally}.",
                        "This confirms parser-level structure only; target-platform compatibility remains unverified.");
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException or
                NotSupportedException or ArgumentException or OverflowException)
            {
                Add(
                    report,
                    "Critical",
                    "Model inspection failed",
                    item.Record.RelativePath,
                    ex.Message,
                    "Check that the OBJ is readable and repair malformed content.");
            }
        }

        if (objs.Count == 0)
        {
            Add(
                report,
                "Unknown",
                "No supported model files",
                root,
                "No OBJ models were found; other model formats cannot be structurally validated by this build.",
                "Add a format-specific importer for the model formats used by this game.");
        }
    }

    private void AnalyzeTextures(
        string root,
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CompatibilityProfile profile,
        CancellationToken ct)
    {
        long totalMipBytes = 0;

        foreach (var item in files.Where(x => TextureExtensions.Contains(x.Record.Extension)))
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(item.FullPath))
                continue;

            if (item.Record.Extension.Equals(".dds", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var dds = InspectDdsHeader(item.FullPath);
                    long baseBytes = checked((long)dds.Width * dds.Height * 4);
                    long mipBytes = CalculateMipChainBytes(dds.Width, dds.Height, 4);
                    report.EstimatedTextureRgbaBytes += baseBytes;
                    report.EstimatedTextureMipChainBytes += mipBytes;
                    totalMipBytes = checked(totalMipBytes + mipBytes);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "DDS block-compressed texture",
                        StructuralStatus = dds.Width > profile.RecommendedMaxTextureDimension ||
                            dds.Height > profile.RecommendedMaxTextureDimension ? "Needs preparation" : "Header inspected",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Width = dds.Width,
                        Height = dds.Height,
                        BitsPerPixel = dds.BitsPerPixel,
                        EstimatedRgbaBytes = baseBytes,
                        EstimatedMipChainBytes = mipBytes,
                        EstimatedBc1MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(dds.Width, dds.Height, Xbox360ResourcePlanner.TextureFormat.Bc1, dds.MipCount).MipChainBytes,
                        EstimatedBc2MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(dds.Width, dds.Height, Xbox360ResourcePlanner.TextureFormat.Bc2, dds.MipCount).MipChainBytes,
                        EstimatedBc3MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(dds.Width, dds.Height, Xbox360ResourcePlanner.TextureFormat.Bc3, dds.MipCount).MipChainBytes,
                        EstimatedBc4MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(dds.Width, dds.Height, Xbox360ResourcePlanner.TextureFormat.Bc4, dds.MipCount).MipChainBytes,
                         EstimatedBc5MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(dds.Width, dds.Height, Xbox360ResourcePlanner.TextureFormat.Bc5, dds.MipCount).MipChainBytes,
                        Notes =
                        [
                            $"DDS format: {dds.Format}; mip levels: {dds.MipCount}; compressed payload bytes: {dds.PayloadBytes}.",
                            "DDS header and declared block-compressed mip payload were structurally checked; the conversion service decodes legacy DXT1-DXT5/BC5 and DX10 BC1-BC5 blocks (BC4 previews as grayscale), while Xbox 360 texture tiling/swizzling remains unsupported."
                        ]
                    });
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException or NotSupportedException or OverflowException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "DDS texture",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "DDS inspection failed", item.Record.RelativePath,
                        ex.Message, "Use a structurally valid DDS with a supported legacy DXT1-DXT5/BC5 or DX10 BC1-BC5 block-compression format; DX10 arrays, cubemaps, volumes and Xbox-specific swizzled payloads are not converted.");
                    continue;
                }
            }

            if (item.Record.Extension.Equals(".tga", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var tga = InspectTgaHeader(item.FullPath);
                    long baseBytes = checked((long)tga.Width * tga.Height * 4);
                    long mipBytes = CalculateMipChainBytes(tga.Width, tga.Height, 4);
                    report.EstimatedTextureRgbaBytes += baseBytes;
                    report.EstimatedTextureMipChainBytes += mipBytes;
                    totalMipBytes = checked(totalMipBytes + mipBytes);
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "Uncompressed TGA texture",
                        StructuralStatus = tga.Width > profile.RecommendedMaxTextureDimension ||
                            tga.Height > profile.RecommendedMaxTextureDimension ? "Needs preparation" : "Dimensions inspected",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Width = tga.Width,
                        Height = tga.Height,
                        BitsPerPixel = tga.BitsPerPixel,
                        EstimatedRgbaBytes = baseBytes,
                        EstimatedMipChainBytes = mipBytes,
                        EstimatedBc1MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(tga.Width, tga.Height, Xbox360ResourcePlanner.TextureFormat.Bc1).MipChainBytes,
                        EstimatedBc2MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(tga.Width, tga.Height, Xbox360ResourcePlanner.TextureFormat.Bc2).MipChainBytes,
                        EstimatedBc3MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(tga.Width, tga.Height, Xbox360ResourcePlanner.TextureFormat.Bc3).MipChainBytes,
                        EstimatedBc4MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(tga.Width, tga.Height, Xbox360ResourcePlanner.TextureFormat.Bc4).MipChainBytes,
                         EstimatedBc5MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(tga.Width, tga.Height, Xbox360ResourcePlanner.TextureFormat.Bc5).MipChainBytes,
                        Notes = ["TGA header, supported pixel depth and pixel payload bounds were checked.",
                            "Full pixel decoding is performed by the texture conversion service; console texture encoding is not."]
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException or NotSupportedException or OverflowException)
                {
                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "TGA texture",
                        StructuralStatus = "Invalid or unsupported",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [ex.Message]
                    });
                    Add(report, "Warning", "TGA inspection failed", item.Record.RelativePath,
                        ex.Message, "Use uncompressed grayscale or true-color TGA with valid dimensions and descriptor metadata.");
                }
                continue;
            }

            if (!item.Record.Extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase))
            {
                if (RasterExtensions.Contains(item.Record.Extension))
                {
                    try
                    {
                        BitmapDecoder decoder = BitmapDecoder.Create(
                            new Uri(item.FullPath),
                            BitmapCreateOptions.None,
                            BitmapCacheOption.OnLoad);

                        if (decoder.Frames.Count == 0)
                            throw new InvalidDataException("Raster image contains no decodable frames.");
                        if (decoder.Frames.Count > 1)
                            throw new NotSupportedException("Multi-frame raster images require frame-aware texture conversion; no frame was selected implicitly.");

                        {
                            BitmapFrame frame = decoder.Frames[0];

                            int width = frame.PixelWidth;
                            int height = frame.PixelHeight;
                            int bpp = frame.Format.BitsPerPixel;

                            if (width <= 0 || height <= 0)
                                throw new InvalidDataException("The decoded image has invalid dimensions.");

                            long baseBytes = checked((long)width * height * 4);
                            long mipBytes = CalculateMipChainBytes(width, height, 4);

                            report.EstimatedTextureRgbaBytes += baseBytes;
                            report.EstimatedTextureMipChainBytes += mipBytes;
                            totalMipBytes = checked(totalMipBytes + mipBytes);

                            string status =
                                width > profile.RecommendedMaxTextureDimension ||
                                height > profile.RecommendedMaxTextureDimension
                                    ? "Needs preparation"
                                    : "Dimensions inspected";

                            report.Assets.Add(new AssetValidationResult
                            {
                                Asset = item.Record.RelativePath,
                                AssetType = "Raster texture",
                                StructuralStatus = status,
                                PlatformStatus = "Unverified",
                                SizeBytes = item.Record.SizeBytes,
                                Width = width,
                                Height = height,
                                BitsPerPixel = bpp,
                                EstimatedRgbaBytes = baseBytes,
                                EstimatedMipChainBytes = mipBytes,
                                EstimatedBc1MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(width, height, Xbox360ResourcePlanner.TextureFormat.Bc1).MipChainBytes,
                                EstimatedBc2MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(width, height, Xbox360ResourcePlanner.TextureFormat.Bc2).MipChainBytes,
                                EstimatedBc3MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(width, height, Xbox360ResourcePlanner.TextureFormat.Bc3).MipChainBytes,
                                EstimatedBc4MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(width, height, Xbox360ResourcePlanner.TextureFormat.Bc4).MipChainBytes,
                         EstimatedBc5MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(width, height, Xbox360ResourcePlanner.TextureFormat.Bc5).MipChainBytes,
                                Notes =
                                [
                                    "Decoded with the built-in Windows Imaging Component codec.",
                                    "PNG/JPEG/BMP/TIFF raster decoding and conversion are supported; console-specific texture encoding is not."
                                ]
                            });

                            if ((width & (width - 1)) != 0 ||
                                (height & (height - 1)) != 0)
                            {
                                Add(
                                    report,
                                    "Info",
                                    "Non-power-of-two texture",
                                    item.Record.RelativePath,
                                    $"Texture is {width} × {height}; one or both dimensions are not powers of two.",
                                    "Check the target engine's NPOT rules.");
                            }

                            if (width > profile.RecommendedMaxTextureDimension ||
                                height > profile.RecommendedMaxTextureDimension)
                            {
                                Add(
                                    report,
                                    Severity(profile, "TextureDimensionExceeded", "Warning"),
                                    "Texture dimension recommendation exceeded",
                                    item.Record.RelativePath,
                                    $"{width} × {height} exceeds the profile recommendation of {profile.RecommendedMaxTextureDimension}.",
                                    "Resize or split after reviewing visual quality; this is not an official hardware limit.");
                            }

                            continue;
                        }

                        throw new InvalidDataException("The image decoder returned no frames.");
                    }
                    catch (Exception ex) when (
                        ex is IOException or UnauthorizedAccessException or
                        NotSupportedException or ArgumentException or FormatException or
                        InvalidOperationException or OverflowException)
                    {
                        report.Assets.Add(new AssetValidationResult
                        {
                            Asset = item.Record.RelativePath,
                            AssetType = "Raster texture",
                            StructuralStatus = "Invalid or unsupported",
                            PlatformStatus = "Unverified",
                            SizeBytes = item.Record.SizeBytes,
                            Notes = [ex.Message]
                        });
                        Add(
                            report,
                            "Warning",
                            "Raster texture inspection failed",
                            item.Record.RelativePath,
                            ex.Message,
                            "Check the image file and its codec support; multi-frame images require frame-aware conversion.");
                    }
                }

                report.UnsupportedTextureCount++;

                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "Texture",
                    StructuralStatus = "Not decoded",
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = ["A decoder for this texture format is not included."]
                });

                Add(
                    report,
                    "Unknown",
                    "Texture format unverified",
                    item.Record.RelativePath,
                    $"'{item.Record.Extension}' is recognized as a texture extension but is not decoded by the current pipeline.",
                    "Decode and inspect the texture, then convert to a format supported by the target engine/toolchain.");

                continue;
            }

            report.PpmTextureCount++;

            try
            {
                PpmInspectionReport p = _ppmInspector.Inspect(item.FullPath);

                // Do not report an invalid PPM as a valid texture.
                if (!p.IsValid || p.Width <= 0 || p.Height <= 0)
                {
                    string details = p.Warnings.Count > 0
                        ? string.Join(" ", p.Warnings)
                        : "The PPM inspector reported invalid image data.";

                    report.Assets.Add(new AssetValidationResult
                    {
                        Asset = item.Record.RelativePath,
                        AssetType = "PPM texture",
                        StructuralStatus = "Invalid",
                        PlatformStatus = "Unverified",
                        SizeBytes = item.Record.SizeBytes,
                        Notes = [details]
                    });

                    Add(
                        report,
                        "Critical",
                        "Invalid PPM texture",
                        item.Record.RelativePath,
                        details,
                        "Repair the PPM header, dimensions, maximum channel value or pixel data before conversion.");

                    continue;
                }

                long baseBytes = checked((long)p.Width * p.Height * 4);
                long mipBytes = CalculateMipChainBytes(p.Width, p.Height, 4);

                totalMipBytes = checked(totalMipBytes + mipBytes);

                report.EstimatedPpmRgbaBytes += baseBytes;
                report.EstimatedPpmRgbaWithMipmapsBytes += mipBytes;
                report.EstimatedTextureRgbaBytes += baseBytes;
                report.EstimatedTextureMipChainBytes += mipBytes;

                string status =
                    p.Width > profile.RecommendedMaxTextureDimension ||
                    p.Height > profile.RecommendedMaxTextureDimension
                        ? "Needs preparation"
                        : "Valid";

                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "PPM texture",
                    StructuralStatus = status,
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Width = p.Width,
                    Height = p.Height,
                    BitsPerPixel = 24,
                    EstimatedRgbaBytes = baseBytes,
                    EstimatedMipChainBytes = mipBytes,
                    EstimatedBc1MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(p.Width, p.Height, Xbox360ResourcePlanner.TextureFormat.Bc1).MipChainBytes,
                    EstimatedBc2MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(p.Width, p.Height, Xbox360ResourcePlanner.TextureFormat.Bc2).MipChainBytes,
                    EstimatedBc3MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(p.Width, p.Height, Xbox360ResourcePlanner.TextureFormat.Bc3).MipChainBytes,
                    EstimatedBc4MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(p.Width, p.Height, Xbox360ResourcePlanner.TextureFormat.Bc4).MipChainBytes,
                         EstimatedBc5MipChainBytes = Xbox360ResourcePlanner.EstimateTexture(p.Width, p.Height, Xbox360ResourcePlanner.TextureFormat.Bc5).MipChainBytes,
                    Notes =
                    [
                        $"Max channel value: {p.MaxColorValue}",
                        $"Unique colors: {p.UniqueColors}",
                        "PPM-to-PNG/BMP/JPEG/TIFF conversion is implemented; console texture encoding is not."
                    ]
                });

                if ((p.Width & (p.Width - 1)) != 0 ||
                    (p.Height & (p.Height - 1)) != 0)
                {
                    Add(
                        report,
                        "Info",
                        "Non-power-of-two texture",
                        item.Record.RelativePath,
                        $"Texture is {p.Width} × {p.Height}; one or both dimensions are not powers of two.",
                        "Check the target engine's NPOT rules or resize while preserving aspect ratio.");
                }

                if (p.Width > profile.RecommendedMaxTextureDimension ||
                    p.Height > profile.RecommendedMaxTextureDimension)
                {
                    Add(
                        report,
                        Severity(profile, "TextureDimensionExceeded", "Warning"),
                        "Texture dimension recommendation exceeded",
                        item.Record.RelativePath,
                        $"{p.Width} × {p.Height} exceeds the profile's recommended maximum dimension of {profile.RecommendedMaxTextureDimension}.",
                        "Resize or split the texture after reviewing visual quality; the profile value is not an official hardware limit.");
                }

                if (p.UniqueColors <= 16)
                {
                    Add(
                        report,
                        "Info",
                        "Limited texture color variety",
                        item.Record.RelativePath,
                        $"Only {p.UniqueColors} unique color(s) detected.",
                        "Confirm this is intentional (for example a mask or palette texture).");
                }

                foreach (string warning in p.Warnings)
                {
                    Add(
                        report,
                        "Warning",
                        "PPM inspection detail",
                        item.Record.RelativePath,
                        warning,
                        "Review the PPM inspection warning and confirm the source texture is correct.");
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException or
                NotSupportedException or ArgumentException or OverflowException)
            {
                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "PPM texture",
                    StructuralStatus = "Invalid",
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = [ex.Message]
                });

                Add(
                    report,
                    "Critical",
                    "PPM inspection failed",
                    item.Record.RelativePath,
                    ex.Message,
                    "Check PPM header, dimensions, encoding and pixel data.");
            }
        }

        report.EstimatedTextureBc1MipChainBytes = report.Assets.Sum(asset => asset.EstimatedBc1MipChainBytes ?? 0);
        report.EstimatedTextureBc2MipChainBytes = report.Assets.Sum(asset => asset.EstimatedBc2MipChainBytes ?? 0);
        report.EstimatedTextureBc3MipChainBytes = report.Assets.Sum(asset => asset.EstimatedBc3MipChainBytes ?? 0);
        report.EstimatedTextureBc4MipChainBytes = report.Assets.Sum(asset => asset.EstimatedBc4MipChainBytes ?? 0);
        report.EstimatedTextureBc5MipChainBytes = report.Assets.Sum(asset => asset.EstimatedBc5MipChainBytes ?? 0);

        if (totalMipBytes > profile.RecommendedTextureMemoryBudgetBytes)
        {
            Add(
                report,
                "Warning",
                "Texture memory recommendation exceeded",
                root,
                $"Combined estimated RGBA mip-chain memory for inspected textures is {FormatBytes(totalMipBytes)}, above the profile planning budget of {FormatBytes(profile.RecommendedTextureMemoryBudgetBytes)}.",
                "Review texture residency, compression, streaming and mip policy. The budget is a configurable planning heuristic, not an official console limit.");
        }
    }

    private static NotSupportedException DescribeUnsupportedXboxDds(FileStream stream)
    {
        Span<byte> extension = stackalloc byte[XboxDdsExtension.Size];
        try
        {
            stream.ReadExactly(extension);
        }
        catch (EndOfStreamException ex)
        {
            return new NotSupportedException("Xbox DDS extension header is truncated.", ex);
        }

        return new NotSupportedException(
            $"Xbox-specific DDS extension detected ({XboxDdsExtension.Describe(extension)}). The platform-specific tile mode and swizzled payload require a decoder matched to the target Xbox graphics platform and XDK/GDK generation.");
    }

    private static (int Width, int Height, int BitsPerPixel, string Format, int MipCount, long PayloadBytes) InspectDdsHeader(string path)
    {
        const long maximumLength = 512L * 1024 * 1024;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 128 || stream.Length > maximumLength)
            throw new InvalidDataException("DDS file length is outside the supported structural inspection range.");

        Span<byte> header = stackalloc byte[128];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("DDS "u8))
            throw new InvalidDataException("DDS magic is invalid.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[76..80]) != 32)
            throw new InvalidDataException("DDS header or pixel-format structure size is invalid.");

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        uint heightValue = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);
        uint widthValue = BinaryPrimitives.ReadUInt32LittleEndian(header[16..20]);
        uint mipValue = BinaryPrimitives.ReadUInt32LittleEndian(header[28..32]);
        uint pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian(header[80..84]);
        uint fourCc = BinaryPrimitives.ReadUInt32LittleEndian(header[84..88]);
        uint caps = BinaryPrimitives.ReadUInt32LittleEndian(header[108..112]);
        uint caps2 = BinaryPrimitives.ReadUInt32LittleEndian(header[112..116]);
        uint depthValue = BinaryPrimitives.ReadUInt32LittleEndian(header[24..28]);
        const uint ddsdMipMapCount = 0x00020000;
        const uint ddsdDepth = 0x00800000;
        const uint ddsCapsComplex = 0x00000008;
        const uint ddsCapsTexture = 0x00001000;
        const uint ddsCapsMipMap = 0x00400000;

        if ((flags & 0x1007) != 0x1007 || (pixelFlags & 0x4) == 0)
            throw new InvalidDataException("DDS is missing required dimensions or a FourCC compressed pixel format.");
        if ((caps & ddsCapsTexture) == 0)
            throw new InvalidDataException("DDS texture capability flag is missing.");
        // This inspector accounts for one 2D image and its mip chain only.
        // Cubemaps and volume textures need face/slice-aware payload sizing.
        const uint ddsCaps2CubeMapAndFaces = 0x0000FE00;
        const uint ddsCaps2Volume = 0x00200000;
        if ((caps2 & (ddsCaps2CubeMapAndFaces | ddsCaps2Volume)) != 0 ||
            (flags & ddsdDepth) != 0 || depthValue > 1)
            throw new NotSupportedException("DDS cubemaps and volume textures are not supported by the current 2D texture inspector.");
        if (widthValue is 0 or > 32768 || heightValue is 0 or > 32768 ||
            checked((long)widthValue * heightValue) > 25_000_000)
            throw new InvalidDataException("DDS dimensions exceed the supported safety limits.");

        bool declaresMipCount = (flags & ddsdMipMapCount) != 0;
        if ((declaresMipCount && mipValue == 0) || (!declaresMipCount && mipValue > 1))
            throw new InvalidDataException("DDS mip-count field conflicts with its header flags.");

        int width = checked((int)widthValue);
        int height = checked((int)heightValue);
        int mipCount = declaresMipCount ? checked((int)mipValue) : 1;
        int maximumMipCount = 1;
        for (int dimension = Math.Max(width, height); dimension > 1; dimension >>= 1)
            maximumMipCount++;
        if (mipCount < 1 || mipCount > maximumMipCount)
            throw new InvalidDataException("DDS mip count exceeds the dimensions' possible mip chain.");

        bool hasComplexCap = (caps & ddsCapsComplex) != 0;
        bool hasMipMapCap = (caps & ddsCapsMipMap) != 0;
        if (hasComplexCap != hasMipMapCap || (mipCount > 1 && (!hasComplexCap || !hasMipMapCap)))
            throw new InvalidDataException("DDS mip levels require matching COMPLEX and MIPMAP capability flags.");

        string format;
        int blockBytes;
        int bitsPerPixel;
        int headerBytes = 128;
        if (fourCc == 0x30315844)
        {
            Span<byte> dx10 = stackalloc byte[20];
            try
            {
                stream.ReadExactly(dx10);
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("DDS DX10 extended header is truncated.", ex);
            }

            uint dxgiFormat = BinaryPrimitives.ReadUInt32LittleEndian(dx10[..4]);
            uint resourceDimension = BinaryPrimitives.ReadUInt32LittleEndian(dx10[4..8]);
            uint miscFlag = BinaryPrimitives.ReadUInt32LittleEndian(dx10[8..12]);
            uint arraySize = BinaryPrimitives.ReadUInt32LittleEndian(dx10[12..16]);
            uint miscFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(dx10[16..20]);
            if (resourceDimension != 3)
                throw new NotSupportedException("DDS DX10 resource dimension must be TEXTURE2D for this inspector.");
            if (arraySize != 1)
                throw new NotSupportedException("DDS DX10 texture arrays require array-aware payload inspection.");
            if ((miscFlag & ~0x4u) != 0)
                throw new InvalidDataException("DDS DX10 miscFlag contains reserved or unsupported bits.");
            if ((miscFlag & 0x4) != 0)
                throw new NotSupportedException("DDS DX10 cubemaps require face-aware payload inspection.");
            if ((miscFlags2 & ~0x7u) != 0 || (miscFlags2 & 0x7u) > 4)
                throw new InvalidDataException("DDS DX10 alpha-mode metadata contains invalid or reserved bits.");

            (format, blockBytes, bitsPerPixel) = dxgiFormat switch
            {
                71 => ("DXGI BC1_UNORM", 8, 4),
                72 => ("DXGI BC1_UNORM_SRGB", 8, 4),
                74 => ("DXGI BC2_UNORM", 16, 8),
                75 => ("DXGI BC2_UNORM_SRGB", 16, 8),
                77 => ("DXGI BC3_UNORM", 16, 8),
                78 => ("DXGI BC3_UNORM_SRGB", 16, 8),
                80 => ("DXGI BC4_UNORM", 8, 4),
                81 => ("DXGI BC4_SNORM", 8, 4),
                83 => ("DXGI BC5_UNORM", 16, 8),
                84 => ("DXGI BC5_SNORM", 16, 8),
                95 => ("DXGI BC6H_UF16", 16, 8),
                96 => ("DXGI BC6H_SF16", 16, 8),
                98 => ("DXGI BC7_UNORM", 16, 8),
                99 => ("DXGI BC7_UNORM_SRGB", 16, 8),
                _ => throw new NotSupportedException(
                    $"DDS DX10 DXGI format {dxgiFormat} is not supported by structural inspection.")
            };
            headerBytes = 148;
        }
        else
        {
            format = fourCc switch
            {
                0x31545844 => "DXT1",
                0x32545844 => "DXT2",
                0x33545844 => "DXT3",
                0x34545844 => "DXT4",
                0x35545844 => "DXT5",
                0x32495441 => "ATI2/BC5",
                0x55354342 => "BC5U",
                0x53354342 => "BC5S",
                0x584F4258 => throw DescribeUnsupportedXboxDds(stream),
                _ => throw new NotSupportedException("DDS FourCC compression is not supported by structural inspection.")
            };
            blockBytes = format == "DXT1" ? 8 : 16;
            bitsPerPixel = format == "DXT1" ? 4 : 8;
        }
        long requiredPayload = 0;
        int mipWidth = width, mipHeight = height;
        for (int level = 0; level < mipCount; level++)
        {
            long blocksWide = Math.Max(1, (mipWidth + 3L) / 4);
            long blocksHigh = Math.Max(1, (mipHeight + 3L) / 4);
            requiredPayload = checked(requiredPayload + blocksWide * blocksHigh * blockBytes);
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        long payloadBytes = stream.Length - headerBytes;
        if (payloadBytes < requiredPayload)
            throw new InvalidDataException($"DDS compressed mip payload is truncated; expected at least {requiredPayload} bytes but found {payloadBytes}.");
        return (width, height, bitsPerPixel, format, mipCount, payloadBytes);
    }

    private static (int Width, int Height, int BitsPerPixel) InspectTgaHeader(string path)
    {
        const long maximumLength = 256L * 1024 * 1024;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 18 || stream.Length > maximumLength)
            throw new InvalidDataException("TGA file length is outside the supported inspection range.");

        Span<byte> header = stackalloc byte[18];
        stream.ReadExactly(header);

        int idLength = header[0];
        int colorMapType = header[1];
        int imageType = header[2];
        int width = header[12] | header[13] << 8;
        int height = header[14] | header[15] << 8;
        int bitsPerPixel = header[16];
        int alphaBits = header[17] & 0x0F;

        if (colorMapType != 0)
            throw new NotSupportedException("Color-mapped TGA is not supported.");
        if (imageType is not (2 or 3 or 10 or 11))
            throw new NotSupportedException("TGA image type must be uncompressed or RLE true-color/grayscale.");
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 ||
            (long)width * height > 25_000_000)
            throw new InvalidDataException("TGA dimensions exceed the supported safety limits.");

        bool trueColor = imageType is 2 or 10;
        bool grayscale = imageType is 3 or 11;
        bool rle = imageType is 10 or 11;
        if ((trueColor && bitsPerPixel is not (16 or 24 or 32)) ||
            (grayscale && bitsPerPixel is not (8 or 16)))
            throw new NotSupportedException("TGA true-color must be 16/24/32-bit and grayscale must be 8-bit or 16-bit grayscale-alpha.");

        if ((header[17] & 0xC0) != 0 ||
            (grayscale && ((bitsPerPixel == 8 && alphaBits != 0) || (bitsPerPixel == 16 && alphaBits != 8))) ||
            (trueColor && bitsPerPixel == 16 && alphaBits is not (0 or 1)) ||
            (trueColor && bitsPerPixel == 24 && alphaBits != 0) ||
            (trueColor && bitsPerPixel == 32 && alphaBits is not (0 or 8)))
            throw new InvalidDataException("TGA descriptor interleave or alpha-bit metadata is unsupported or inconsistent.");

        int bytesPerPixel = bitsPerPixel / 8;
        long pixelStart = checked(18L + idLength);
        if (pixelStart > stream.Length)
            throw new InvalidDataException("TGA image ID field extends beyond the file.");

        if (!rle)
        {
            long requiredLength = checked(pixelStart + (long)width * height * bytesPerPixel);
            if (requiredLength > stream.Length)
                throw new InvalidDataException("TGA pixel payload is truncated.");
        }
        else
        {
            stream.Position = pixelStart;
            long remainingPixels = (long)width * height;
            while (remainingPixels > 0)
            {
                int packetHeader = stream.ReadByte();
                if (packetHeader < 0)
                    throw new InvalidDataException("TGA RLE packet header is truncated.");

                int packetPixels = (packetHeader & 0x7F) + 1;
                if (packetPixels > remainingPixels)
                    throw new InvalidDataException("TGA RLE packet expands beyond the declared image dimensions.");

                long packetBytes = (packetHeader & 0x80) != 0
                    ? bytesPerPixel
                    : (long)packetPixels * bytesPerPixel;
                if (packetBytes > stream.Length - stream.Position)
                    throw new InvalidDataException("TGA RLE packet pixel data is truncated.");

                stream.Position += packetBytes;
                remainingPixels -= packetPixels;
            }
        }

        return (width, height, bitsPerPixel);
    }

    private static void AnalyzeShaders(
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CancellationToken cancellationToken)
    {
        foreach (var item in files.Where(x => x.Record.Category == "Shader"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var shaderStream = new FileStream(
                    item.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (shaderStream.Length <= 0 || shaderStream.Length > 16L * 1024 * 1024)
                    throw new InvalidDataException("Shader source must be between 1 byte and 16 MB.");

                using var shaderReader = new StreamReader(
                    shaderStream, new UTF8Encoding(false, true),
                    detectEncodingFromByteOrderMarks: false);
                string source = shaderReader.ReadToEnd();
                string sanitized = StripShaderCommentsAndStrings(source, out bool terminated);
                if (!terminated)
                    throw new InvalidDataException("Shader source contains an unterminated block comment or string literal.");

                var delimiters = new Stack<char>();
                foreach (char value in sanitized)
                {
                    if (value is '{' or '(' or '[')
                        delimiters.Push(value);
                    else if (value is '}' or ')' or ']')
                    {
                        if (delimiters.Count == 0)
                            throw new InvalidDataException("Shader source contains an unmatched closing delimiter.");
                        char opening = delimiters.Pop();
                        if ((opening, value) is not (('{', '}') or ('(', ')') or ('[', ']')))
                            throw new InvalidDataException("Shader source contains mismatched delimiters.");
                    }
                }
                if (delimiters.Count > 0)
                    throw new InvalidDataException("Shader source contains an unclosed brace, parenthesis or bracket.");

                var notes = new List<string>();
                string extension = item.Record.Extension;
                bool translatableSource = extension.Equals(".hlsl", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".fx", StringComparison.OrdinalIgnoreCase);
                if (!translatableSource)
                    notes.Add($"'{extension}' source requires a translation or engine-specific import step before Xbox 360 shader compilation.");

                var profiles = Regex.Matches(
                    sanitized,
                    @"\b(?:vs|ps|gs|hs|ds|cs)_[0-9]_[0-9]\b",
                    RegexOptions.IgnoreCase)
                    .Select(match => match.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var highProfiles = profiles.Where(profile =>
                {
                    Match match = Regex.Match(profile, @"_([0-9])_([0-9])$");
                    return match.Success && int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) > 3;
                }).ToList();

                if (profiles.Count > 0)
                    notes.Add("Declared shader profiles: " + string.Join(", ", profiles) + ".");
                if (highProfiles.Count > 0)
                    notes.Add("Shader profiles above the Xbox 360-era shader model 3 target require redesign or a compatible lower-profile implementation: " +
                        string.Join(", ", highProfiles) + ".");

                // Shader Model 4/5 resource-object types and system-value semantics
                // are not interchangeable with the Xbox 360-era Shader Model 3
                // sampler/semantic model. These are compatibility signals, not a
                // substitute for compiling with the target SDK.
                string[] unsupportedTokens =
                [
                    "Texture1D", "Texture2D", "Texture3D", "TextureCube",
                    "Texture1DArray", "Texture2DArray", "TextureCubeArray",
                    "SamplerState", "SamplerComparisonState",
                    "Buffer", "Buffer1D", "Buffer2D", "Buffer3D",
                    "RWTexture", "RWBuffer", "StructuredBuffer",
                    "ByteAddressBuffer", "AppendStructuredBuffer",
                    "ConsumeStructuredBuffer", "groupshared", "numthreads",
                    "SV_DispatchThreadID", "SV_GroupThreadID", "SV_GroupID",
                    "SV_GroupIndex", "SV_VertexID", "SV_InstanceID",
                    "SV_PrimitiveID", "SV_IsFrontFace", "SV_Coverage",
                    "Interlocked", "WaveActive", "WavePrefix", "HullShader",
                    "DomainShader", "tessellation"
                ];
                var detectedFeatures = unsupportedTokens.Where(token =>
                    Regex.IsMatch(sanitized, $@"\b{Regex.Escape(token)}\w*\b", RegexOptions.IgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (detectedFeatures.Count > 0)
                    notes.Add("Potentially unsupported modern GPU resource types, semantics or pipeline features detected: " +
                        string.Join(", ", detectedFeatures) +
                        ". Confirm each feature against the Xbox 360 Shader Model 3 toolchain and rewrite it where necessary.");

                Match targetProfile = Regex.Match(
                    sanitized,
                    @"#\s*pragma\s+target\s+(\d+)\.(\d+)",
                    RegexOptions.IgnoreCase);
                if (targetProfile.Success && int.TryParse(targetProfile.Groups[1].Value, out int targetMajor) &&
                    targetMajor > 3)
                    notes.Add($"Shader pragma target {targetProfile.Groups[1].Value}.{targetProfile.Groups[2].Value} exceeds shader model 3.");

                if (Regex.IsMatch(sanitized, @"#\s*version\s+\d+", RegexOptions.IgnoreCase))
                    notes.Add("GLSL version directive detected; GLSL source is not directly compilable by the Xbox 360 shader toolchain.");

                notes.Add("Static source inspection only: no HLSL compiler, Xbox 360 shader bytecode generation, instruction-count validation or runtime shader test was performed.");

                bool needsPreparation = !translatableSource || highProfiles.Count > 0 ||
                    detectedFeatures.Count > 0 || targetProfile.Success &&
                    int.TryParse(targetProfile.Groups[1].Value, out int targetLevel) && targetLevel > 3;
                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "Shader source",
                    StructuralStatus = needsPreparation ? "Needs preparation" : "Source inspected",
                    PlatformStatus = "Uncompiled; Xbox 360 compatibility unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = notes
                });

                if (highProfiles.Count > 0 || detectedFeatures.Count > 0 || !translatableSource)
                    Add(report, "Warning", "Shader requires compatibility work", item.Record.RelativePath,
                        string.Join(" ", notes.Where(note =>
                            note.Contains("requires", StringComparison.OrdinalIgnoreCase) ||
                            note.Contains("above", StringComparison.OrdinalIgnoreCase) ||
                            note.Contains("Potentially unsupported", StringComparison.OrdinalIgnoreCase) ||
                            note.Contains("GLSL", StringComparison.OrdinalIgnoreCase))),
                        "Rewrite unsupported features and target an Xbox 360-compatible shader profile, then compile with the appropriate platform toolchain.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidDataException or DecoderFallbackException or ArgumentException or RegexMatchTimeoutException)
            {
                report.Assets.Add(new AssetValidationResult
                {
                    Asset = item.Record.RelativePath,
                    AssetType = "Shader source",
                    StructuralStatus = "Invalid or unreadable",
                    PlatformStatus = "Unverified",
                    SizeBytes = item.Record.SizeBytes,
                    Notes = [ex.Message]
                });
                Add(report, "Warning", "Shader source inspection failed", item.Record.RelativePath,
                    ex.Message, "Check source encoding and syntax before attempting shader conversion.");
            }
        }
    }

    private static string StripShaderCommentsAndStrings(string source, out bool terminated)
    {
        var result = new StringBuilder(source.Length);
        bool lineComment = false;
        bool blockComment = false;
        bool stringLiteral = false;
        bool characterLiteral = false;
        bool escaped = false;
        terminated = true;

        for (int i = 0; i < source.Length; i++)
        {
            char current = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (lineComment)
            {
                if (current == '\n')
                {
                    lineComment = false;
                    result.Append('\n');
                }
                else
                    result.Append(' ');
                continue;
            }

            if (blockComment)
            {
                if (current == '*' && next == '/')
                {
                    result.Append("  ");
                    i++;
                    blockComment = false;
                }
                else
                    result.Append(current == '\n' ? '\n' : ' ');
                continue;
            }

            if (stringLiteral || characterLiteral)
            {
                if (escaped)
                {
                    escaped = false;
                    result.Append(current == '\n' ? '\n' : ' ');
                    continue;
                }
                if (current == '\\')
                {
                    escaped = true;
                    result.Append(' ');
                    continue;
                }
                if ((stringLiteral && current == '"') || (characterLiteral && current == '\''))
                {
                    stringLiteral = false;
                    characterLiteral = false;
                    result.Append(' ');
                    continue;
                }
                if (current == '\n')
                    terminated = false;
                result.Append(current == '\n' ? '\n' : ' ');
                continue;
            }

            if (current == '/' && next == '/')
            {
                lineComment = true;
                result.Append("  ");
                i++;
            }
            else if (current == '/' && next == '*')
            {
                blockComment = true;
                result.Append("  ");
                i++;
            }
            else if (current == '"')
            {
                stringLiteral = true;
                result.Append(' ');
            }
            else if (current == '\'')
            {
                characterLiteral = true;
                result.Append(' ');
            }
            else
                result.Append(current);
        }

        if (blockComment || stringLiteral || characterLiteral)
            terminated = false;
        return result.ToString();
    }

    private static void AnalyzeMaterials(
        string root,
        List<(FileRecord Record, string FullPath)> files,
        CompatibilityReport report,
        CompatibilityProfile profile,
        CancellationToken ct)
    {
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var obj in files.Where(x =>
                     x.Record.Extension.Equals(".obj", StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(obj.FullPath))
                continue;

            var refs = new List<string>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (string raw in ReadBoundedLines(obj.FullPath, MaximumObjInspectionBytes, MaximumInspectionLines, ct))
                {
                    string[] tokens = Tokenize(raw);

                    if (tokens.Length == 0)
                        continue;

                    if (tokens[0] == "mtllib")
                        refs.AddRange(tokens.Skip(1));
                    else if (tokens[0] == "usemtl" && tokens.Length > 1)
                        used.Add(string.Join(" ", tokens.Skip(1)));
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Add(
                    report,
                    "Warning",
                    "Material references unreadable",
                    obj.Record.RelativePath,
                    ex.Message,
                    "Check OBJ read permissions.");

                continue;
            }

            var defined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string reference in refs)
            {
                if (!TryResolveInsideRoot(
                        root,
                        Path.GetDirectoryName(obj.FullPath)!,
                        reference,
                        out string mtlPath))
                {
                    Add(
                        report,
                        "Critical",
                        "Invalid material library path",
                        obj.Record.RelativePath,
                        $"MTL path '{reference}' escapes the project root or is invalid.",
                        "Use a project-relative MTL path and keep dependencies inside the project.");

                    continue;
                }

                libraries.Add(mtlPath);

                if (!File.Exists(mtlPath))
                {
                    report.MissingMaterialLibraries++;

                    Add(
                        report,
                        Severity(profile, "MissingDependency", "Warning"),
                        "Missing material library",
                        obj.Record.RelativePath,
                        $"Referenced MTL library was not found: {reference}",
                        "Restore the MTL file or correct the mtllib path.");

                    continue;
                }

                try
                {
                    InspectMtl(
                        mtlPath,
                        obj.Record.RelativePath,
                        defined,
                        report,
                        root,
                        profile,
                        ct);
                }
                catch (Exception ex) when (
                    ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Add(
                        report,
                        "Warning",
                        "Material library unreadable",
                        reference,
                        ex.Message,
                        "Check MTL permissions and contents.");
                }
            }

            foreach (string name in used.Where(n => !defined.Contains(n)))
            {
                report.MissingMaterialDefinitions++;

                Add(
                    report,
                    Severity(profile, "MissingDependency", "Warning"),
                    "Undefined material",
                    obj.Record.RelativePath,
                    $"The OBJ uses material '{name}' but no loaded MTL defines it.",
                    "Add the missing newmtl definition or correct usemtl.");
            }
        }

        report.MaterialLibraryCount = libraries.Count;
    }

    private static void InspectMtl(
        string path,
        string sourceObj,
        HashSet<string> definitions,
        CompatibilityReport report,
        string root,
        CompatibilityProfile profile,
        CancellationToken ct)
    {
        string? material = null;

        foreach (string raw in ReadBoundedLines(
                     path, MaximumMtlInspectionBytes, MaximumMtlInspectionLines, ct))
        {
            string[] tokens = Tokenize(raw);

            if (tokens.Length == 0)
                continue;

            if (tokens[0] == "newmtl" && tokens.Length > 1)
            {
                material = string.Join(" ", tokens.Skip(1));
                definitions.Add(material);
            }

            if (MaterialTextureCommands.Contains(tokens[0]) && tokens.Length > 1)
            {
                string texture = tokens[^1];

                if (!TryResolveInsideRoot(
                        root,
                        Path.GetDirectoryName(path)!,
                        texture,
                        out string texturePath))
                {
                    Add(
                        report,
                        "Critical",
                        "Invalid material texture path",
                        sourceObj,
                        $"Material '{material}' texture path '{texture}' escapes the project root or is invalid.",
                        "Use a valid project-relative texture path.");

                    continue;
                }

                if (!File.Exists(texturePath))
                {
                    report.MissingMaterialTextures++;

                    Add(
                        report,
                        Severity(profile, "MissingDependency", "Warning"),
                        "Missing material texture",
                        sourceObj,
                        $"Material '{material}' references missing texture '{texture}'.",
                        "Restore the texture or correct the corresponding MTL map property.");
                }

                if (!SupportedMaterialCommands.Contains(tokens[0]))
                {
                    Add(
                        report,
                        "Unknown",
                        "Unverified MTL texture property",
                        sourceObj,
                        $"MTL map property '{tokens[0]}' is checked for its dependency but is not rendered by the current preview pipeline.",
                        "Confirm how the destination renderer maps this property.");
                }
            }
            else if (!SupportedMaterialCommands.Contains(tokens[0]))
            {
                Add(
                    report,
                    "Unknown",
                    "Unverified MTL property",
                    sourceObj,
                    $"MTL property '{tokens[0]}' is not interpreted by the current material preview/export path.",
                    "Confirm how the destination renderer maps this property.");
            }
        }
    }

    public static long CalculateMipChainBytes(
        int width,
        int height,
        int bytesPerPixel)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));

        long total = 0;
        int w = width;
        int h = height;

        while (true)
        {
            total = checked(total + (long)w * h * bytesPerPixel);

            if (w == 1 && h == 1)
                break;

            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }

        return total;
    }

    private static bool TryResolveInsideRoot(
        string root,
        string relative,
        out string full) =>
        TryResolveInsideRoot(root, root, relative, out full);

    private static bool TryResolveInsideRoot(
        string projectRoot,
        string baseDirectory,
        string relative,
        out string full)
    {
        full = "";

        try
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                return false;

            string root = Path.GetFullPath(projectRoot);
            string candidate = Path.GetFullPath(Path.Combine(baseDirectory, relative));

            StringComparison pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            string prefix = root.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (!candidate.StartsWith(prefix, pathComparison) &&
                !candidate.Equals(root, pathComparison))
            {
                return false;
            }

            if (File.Exists(candidate) &&
                (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string? directory = Path.GetDirectoryName(candidate);

            while (!string.IsNullOrEmpty(directory) &&
                   (directory.StartsWith(prefix, pathComparison) ||
                    directory.Equals(root, pathComparison)))
            {
                if (Directory.Exists(directory) &&
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                if (directory.Equals(root, pathComparison))
                    break;

                directory = Path.GetDirectoryName(directory);
            }

            full = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> ReadBoundedLines(
        string path,
        long maximumBytes,
        int maximumLines,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > maximumBytes)
            throw new InvalidDataException(
                $"File exceeds the {maximumBytes / (1024 * 1024)} MB inspection limit.");

        using var reader = new StreamReader(
            stream, detectEncodingFromByteOrderMarks: true);
        int lineCount = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++lineCount > maximumLines)
                throw new InvalidDataException(
                    $"File exceeds the {maximumLines:N0}-line inspection limit.");
            if (line.Length > MaximumInspectionLineLength)
                throw new InvalidDataException(
                    $"File contains a line longer than the {MaximumInspectionLineLength:N0}-character inspection limit.");
            yield return line;
        }
    }

    private static string[] Tokenize(string line) =>
        Regex.Matches(line.Split('#')[0], "\\\"([^\\\"]*)\\\"|\\S+")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Value)
            .ToArray();

    private static string Severity(
        CompatibilityProfile profile,
        string key,
        string fallback)
    {
        if (profile.SeverityRules.TryGetValue(key, out string? value) &&
            !string.IsNullOrWhiteSpace(value))
        {
            return NormalizeSeverity(value);
        }

        return NormalizeSeverity(fallback);
    }

    private static string NormalizeSeverity(string? severity)
    {
        return severity?.Trim().ToLowerInvariant() switch
        {
            "critical" or "error" or "high" => "Critical",
            "warning" or "medium" => "Warning",
            "info" or "information" or "low" => "Info",
            "unknown" or "unverified" => "Unknown",
            _ => "Unknown"
        };
    }

    private static bool IsOneOf(string? value, params string[] options) =>
        options.Any(option =>
            string.Equals(value, option, StringComparison.OrdinalIgnoreCase));

    private static void Add(
        CompatibilityReport report,
        string severity,
        string category,
        string asset,
        string message,
        string recommendation)
    {
        string normalizedSeverity = NormalizeSeverity(severity);
        string issueKey =
            $"{normalizedSeverity.Length}:{normalizedSeverity}" +
            $"{category.Length}:{category}{asset.Length}:{asset}" +
            $"{message.Length}:{message}{recommendation.Length}:{recommendation}";
        if (report.Issues.Count >= MaximumReportedIssues - 1)
        {
            report.SuppressedIssueCount++;
            switch (normalizedSeverity)
            {
                case "Critical": report.SuppressedCriticalIssueCount++; break;
                case "Warning": report.SuppressedWarningIssueCount++; break;
                case "Info": report.SuppressedInfoIssueCount++; break;
                default: report.SuppressedUnknownIssueCount++; break;
            }
            return;
        }

        if (!report.IssueKeys.Add(issueKey))
            return;

        report.Issues.Add(new CompatibilityIssue
        {
            Severity = normalizedSeverity,
            Category = category,
            Asset = asset,
            Message = message,
            Recommendation = recommendation,
            CheckStatus = normalizedSeverity == "Unknown" ? "Unverified" : "Checked"
        });
    }

    private static string FormatBytes(long value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];

        double number = Math.Max(0, value);
        int unitIndex = 0;

        while (number >= 1024 && unitIndex < units.Length - 1)
        {
            number /= 1024;
            unitIndex++;
        }

        return $"{number:0.##} {units[unitIndex]}";
    }
}