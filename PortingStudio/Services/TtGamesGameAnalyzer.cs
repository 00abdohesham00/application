using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace PortingStudio.Services;

public enum TtGamesEngineFamily
{
    CinemaDx9,
    CinemaDx11,
    TfaDx11
}

public sealed record TtGamesGameProfile(
    string Id,
    string DisplayName,
    string Platform,
    TtGamesEngineFamily EngineFamily,
    string ConfidenceNote,
    bool HasXbox360Release);

public sealed record TtGamesPortingAssessment(
    TtGamesGameProfile Source,
    TtGamesGameProfile Target,
    bool SameGame,
    bool SameEngineFamily,
    string Assessment,
    IReadOnlyList<string> Warnings);

public sealed record TtGamesFileTypeCount(string Extension, int Count, long TotalBytes, string Purpose);

public sealed record TtGamesDatArchiveCandidate(
    string RelativePath,
    long SizeBytes,
    string HeaderHex,
    bool HasSameNameHdrCompanion,
    string Assessment,
    string StructuralAssessment = "Not inspected.",
    string PrefixSha256 = "",
    IReadOnlyList<TtGamesDatPhysicalRecord>? PhysicalRecords = null,
    uint PhysicalRecordsOmitted = 0);

public sealed record Ps4MetadataCorrelation(
    string PackageFile,
    string MetadataFile,
    string PackageContentId,
    string? MetadataContentId,
    bool? ContentIdMatches,
    string Assessment);

public sealed record TtGamesGameAnalysisReport(
    string RootPath,
    int FilesScanned,
    long TotalBytes,
    IReadOnlyList<TtGamesFileTypeCount> RecognizedTypes,
    IReadOnlyList<string> UnknownLikelyGameFiles,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<TtGamesGameProfile> CandidateProfiles,
    IReadOnlyList<TtGamesDatArchiveCandidate> DatArchives,
    IReadOnlyList<Ps4PkgHeaderReport>? Ps4Packages = null,
    IReadOnlyList<Ps4SfoReport>? Ps4Metadata = null,
    IReadOnlyList<Ps4MetadataCorrelation>? Ps4MetadataCorrelations = null,
    SourceAssetInventoryReport? SourceAssetInventory = null,
    IReadOnlyList<string>? UnpairedHdrFiles = null)
{
    public int RecognizedFileCount => RecognizedTypes.Sum(item => item.Count);
}

public sealed class TtGamesGameAnalyzer
{
    private const int MaximumFiles = 100_000;
    private const long MaximumTotalBytes = 2L * 1024 * 1024 * 1024 * 1024;
    private const int MaximumDatCandidates = 256;
    private const int DatHeaderPreviewBytes = 32;
    private const int DatPrefixHashBytes = 64 * 1024;

    private static readonly Dictionary<string, string> KnownExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".pkg"] = "PlayStation 4 package container (public header metadata only)",
            [".sfo"] = "PlayStation 4 PARAM.SFO metadata (standalone/readable files only)",
            [".dat"] = "TT Games game archive (layout varies by title/platform)",
            [".hdr"] = "Archive index/header companion used by some later titles",
            [".ghg"] = "Model/character resource (game-specific layout)",
            [".gsc"] = "Scene/model resource (game-specific layout)",
            [".tsh"] = "Texture sheet/container",
            [".dds"] = "DirectDraw Surface texture",
            [".cd"] = "Binary character definition/reference",
            [".apj"] = "Binary character list/reference",
            [".an4"] = "Animation resource (layout varies)",
            [".cu3"] = "Cutscene resource (layout varies)",
            [".adp"] = "ADPCM audio resource",
            [".cbx"] = "Compressed voice/audio resource",
            [".wav"] = "Wave audio",
            [".ogg"] = "Ogg audio",
            [".mp3"] = "MP3 audio",
            [".scp"] = "Script/configuration resource",
            [".giz"] = "Gizmo/interactive level object resource",
            [".fnt"] = "Font resource",
            [".ft2"] = "Font/texture resource"
        };

    public static IReadOnlyList<TtGamesGameProfile> KnownProfiles { get; } =
        Array.AsReadOnly(new[]
        {
            new TtGamesGameProfile("lb3-x360", "LEGO Batman 3: Beyond Gotham", "Xbox 360", TtGamesEngineFamily.CinemaDx9,
                "Known Xbox 360 release; Cinema DX9 family. Profile is a research target, not a confirmed binary-format match.", true),
            new TtGamesGameProfile("lb3-ps4", "LEGO Batman 3: Beyond Gotham", "PlayStation 4", TtGamesEngineFamily.CinemaDx11,
                "Known PS4 release; Cinema DX11 family. Do not assume its archives match the Xbox 360 build.", true),
            new TtGamesGameProfile("ldcsv-ps4", "LEGO DC Super-Villains", "PlayStation 4", TtGamesEngineFamily.TfaDx11,
                "Known PS4 release; TFA DX11 family. No Xbox 360 release is listed in the researched platform matrix.", false)
        });

    public async Task<TtGamesGameAnalysisReport> AnalyzeAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rootPath))
            throw new ArgumentException("A game folder is required.", nameof(rootPath));

        string root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Game folder does not exist: {root}");
        RejectReparsePoint(root);

        var counts = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        var warnings = new List<string>();
        var datPaths = new List<(string FullPath, string RelativePath, long Length)>();
        var datNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hdrPaths = new List<string>();
        var pkgPaths = new List<(string FullPath, string RelativePath)>();
        var sfoPaths = new List<(string FullPath, string RelativePath)>();
        var sourceAssetPaths = new List<string>(MaximumFiles);
        bool pkgLimitWarningAdded = false;
        bool sfoLimitWarningAdded = false;
        var pending = new Stack<string>();
        pending.Push(root);
        int files = 0;
        long totalBytes = 0;

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(directory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                warnings.Add($"Could not inspect '{MakeRelative(root, directory)}': {ex.Message}");
                continue;
            }

            foreach (string entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    warnings.Add($"Could not read attributes for '{MakeRelative(root, entry)}': {ex.Message}");
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    warnings.Add($"Skipped reparse point: {MakeRelative(root, entry)}");
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }

                files++;
                if (files > MaximumFiles)
                    throw new InvalidDataException($"Game analysis stopped: file count exceeds the safety limit of {MaximumFiles:N0}.");

                long length;
                try { length = new FileInfo(entry).Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
                {
                    warnings.Add($"Could not read file size for '{MakeRelative(root, entry)}': {ex.Message}");
                    continue;
                }

                totalBytes = checked(totalBytes + length);
                sourceAssetPaths.Add(entry);
                if (totalBytes > MaximumTotalBytes)
                    throw new InvalidDataException("Game analysis stopped: total scanned file size exceeds 2 TiB.");

                string extension = Path.GetExtension(entry);
                if (extension.Equals(".sfo", StringComparison.OrdinalIgnoreCase) && sfoPaths.Count < 256)
                    sfoPaths.Add((entry, MakeRelative(root, entry)));
                else if (extension.Equals(".sfo", StringComparison.OrdinalIgnoreCase) && !sfoLimitWarningAdded)
                {
                    warnings.Add("PARAM.SFO inspection was capped at 256 files.");
                    sfoLimitWarningAdded = true;
                }

                if (extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase) && pkgPaths.Count < 64)
                    pkgPaths.Add((entry, MakeRelative(root, entry)));
                else if (extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase) && !pkgLimitWarningAdded)
                {
                    warnings.Add("PS4 PKG header inspection was capped at 64 package files.");
                    pkgLimitWarningAdded = true;
                }

                if (extension.Equals(".dat", StringComparison.OrdinalIgnoreCase))
                {
                    datNames.Add(Path.ChangeExtension(entry, null));
                    if (datPaths.Count < MaximumDatCandidates)
                        datPaths.Add((entry, MakeRelative(root, entry), length));
                    else if (datPaths.Count == MaximumDatCandidates)
                        warnings.Add($"DAT candidate listing was capped at {MaximumDatCandidates} files.");
                }

                if (extension.Equals(".hdr", StringComparison.OrdinalIgnoreCase))
                    hdrPaths.Add(entry);

                if (KnownExtensions.TryGetValue(extension, out string? purpose))
                {
                    var current = counts.GetValueOrDefault(extension);
                    counts[extension] = (current.Count + 1, checked(current.Bytes + length));
                }
                else if (LooksLikeGameResourcePath(entry))
                {
                    unknown.Add(MakeRelative(root, entry));
                }
            }
        }

        var recognized = counts
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new TtGamesFileTypeCount(
                pair.Key.ToUpperInvariant(), pair.Value.Count, pair.Value.Bytes, KnownExtensions[pair.Key]))
            .ToArray();

        var datCandidates = new List<TtGamesDatArchiveCandidate>(datPaths.Count);
        foreach (var dat in datPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] prefix = new byte[DatPrefixHashBytes];
            int prefixBytesRead = 0;
            try
            {
                await using var stream = new FileStream(
                    dat.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: DatPrefixHashBytes, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
                while (prefixBytesRead < prefix.Length)
                {
                    int read = await stream.ReadAsync(prefix.AsMemory(prefixBytesRead), cancellationToken);
                    if (read == 0) break;
                    prefixBytesRead += read;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                warnings.Add($"Could not preview DAT header for '{dat.RelativePath}': {ex.Message}");
            }

            string headerHex = Convert.ToHexString(prefix.AsSpan(0, Math.Min(DatHeaderPreviewBytes, prefixBytesRead)));
            string prefixSha256 = prefixBytesRead == 0
                ? string.Empty
                : Convert.ToHexString(SHA256.HashData(prefix.AsSpan(0, prefixBytesRead)));
            string hdrPath = Path.ChangeExtension(dat.FullPath, ".hdr");
            bool hasHdr = false;
            try
            {
                hasHdr = File.Exists(hdrPath) &&
                    (File.GetAttributes(hdrPath) & FileAttributes.ReparsePoint) == 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                warnings.Add($"Could not inspect HDR companion for '{dat.RelativePath}': {ex.Message}");
            }

            string structuralAssessment;
            IReadOnlyList<TtGamesDatPhysicalRecord>? physicalRecords = null;
            uint physicalRecordsOmitted = 0;
            try
            {
                TtGamesDatHeaderReport metadata = new TtGamesDatHeaderInspector().Inspect(
                    dat.FullPath, hasHdr ? hdrPath : null, cancellationToken);
                structuralAssessment = metadata.Assessment;
                physicalRecords = metadata.PhysicalRecords;
                physicalRecordsOmitted = metadata.PhysicalRecordsOmitted;
                if (metadata.Warnings.Count > 0)
                    warnings.AddRange(metadata.Warnings.Select(w => $"DAT '{dat.RelativePath}': {w}"));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException or ArgumentException or OverflowException)
            {
                structuralAssessment = $"Metadata inspection rejected this candidate safely: {ex.Message}";
            }
            datCandidates.Add(new TtGamesDatArchiveCandidate(
                dat.RelativePath,
                dat.Length,
                headerHex,
                hasHdr,
                "Candidate only: archive structure is not parsed beyond bounded metadata triage; payload extraction/decompression is not performed.",
                structuralAssessment,
                prefixSha256,
                physicalRecords,
                physicalRecordsOmitted));
        }

        var pkgReports = new List<Ps4PkgHeaderReport>(pkgPaths.Count);
        foreach (var pkg in pkgPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                pkgReports.Add(new Ps4PkgHeaderInspector().Inspect(pkg.FullPath, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or OverflowException)
            {
                warnings.Add($"PS4 PKG '{pkg.RelativePath}' could not be inspected safely: {ex.Message}");
            }
        }

        var sfoReports = new List<Ps4SfoReport>(sfoPaths.Count);
        foreach (var sfo in sfoPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                sfoReports.Add(new Ps4SfoInspector().Inspect(sfo.FullPath, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException or ArgumentException or OverflowException)
            {
                warnings.Add($"PARAM.SFO '{sfo.RelativePath}' could not be inspected safely: {ex.Message}");
            }
        }

        var metadataCorrelations = new List<Ps4MetadataCorrelation>();
        foreach (Ps4PkgHeaderReport pkg in pkgReports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? packageDirectory = Path.GetDirectoryName(pkg.SourcePath);
            Ps4SfoReport[] adjacentMetadata = sfoReports.Where(item =>
                    string.Equals(Path.GetDirectoryName(item.SourcePath), packageDirectory,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();

            // A content ID can link a PKG and SFO across folders, but only if
            // that identity is unique on both sides of the scanned inventory.
            Ps4SfoReport[] identityMatches = sfoReports.Where(item =>
            {
                string? id = item.Metadata.ContentId;
                return !string.IsNullOrWhiteSpace(pkg.ContentId) &&
                    !string.IsNullOrWhiteSpace(id) &&
                    string.Equals(pkg.ContentId, id, StringComparison.OrdinalIgnoreCase);
            }).ToArray();

            Ps4PkgHeaderReport[] adjacentPackages = pkgReports.Where(item =>
                    string.Equals(Path.GetDirectoryName(item.SourcePath), packageDirectory,
                        StringComparison.OrdinalIgnoreCase))
                .ToArray();
            int packageIdentityCount = string.IsNullOrWhiteSpace(pkg.ContentId) ? 0 : pkgReports.Count(item =>
                string.Equals(item.ContentId, pkg.ContentId, StringComparison.OrdinalIgnoreCase));
            if (adjacentMetadata.Length == 0 && identityMatches.Length == 0) continue;
            Ps4SfoReport? selectedSfo = identityMatches.Length == 1 && packageIdentityCount == 1
                ? identityMatches[0]
                : identityMatches.Length == 0 &&
                    adjacentMetadata.Length == 1 &&
                    adjacentPackages.Length == 1
                    ? adjacentMetadata[0]
                    : null;
            if (selectedSfo is null)
            {
                warnings.Add($"PS4 metadata correlation for PKG '{Path.GetRelativePath(root, pkg.SourcePath)}' is ambiguous: {adjacentMetadata.Length} adjacent SFO file(s), {adjacentPackages.Length} adjacent PKG file(s), {identityMatches.Length} matching SFO file(s), {packageIdentityCount} matching PKG file(s). No arbitrary pairing was made.");
                continue;
            }

            string? metadataContentId = selectedSfo.Metadata.ContentId;
            bool? matches = string.IsNullOrWhiteSpace(metadataContentId)
                ? null
                : string.Equals(pkg.ContentId, metadataContentId, StringComparison.OrdinalIgnoreCase);
            string assessment = matches switch
            {
                true => "SFO CONTENT_ID matches the PKG public-header content ID.",
                false => "The selected SFO CONTENT_ID does not match the PKG public-header content ID.",
                _ => "Selected SFO does not expose CONTENT_ID; direct identity comparison is unavailable."
            };
            metadataCorrelations.Add(new Ps4MetadataCorrelation(
                Path.GetRelativePath(root, pkg.SourcePath).Replace('\\', '/'),
                Path.GetRelativePath(root, selectedSfo.SourcePath).Replace('\\', '/'),
                pkg.ContentId, metadataContentId, matches, assessment));
            if (matches == false)
                warnings.Add($"PS4 metadata mismatch: SFO '{Path.GetRelativePath(root, selectedSfo.SourcePath)}' CONTENT_ID does not match PKG '{Path.GetRelativePath(root, pkg.SourcePath)}'.");
        }

        SourceAssetInventoryReport sourceInventory =
            new SourceAssetClassifier().ClassifyFiles(sourceAssetPaths, root, cancellationToken);
        warnings.AddRange(sourceInventory.Warnings.Select(warning => "Source asset inventory: " + warning));

        return new TtGamesGameAnalysisReport(
            root, files, totalBytes, recognized, unknown.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            warnings, KnownProfiles, datCandidates, pkgReports, sfoReports, metadataCorrelations,
            sourceInventory, hdrPaths.Where(path => !datNames.Contains(Path.ChangeExtension(path, null)))
                .Select(path => MakeRelative(root, path)).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public static TtGamesPortingAssessment AssessPorting(string sourceProfileId, string targetProfileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceProfileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetProfileId);

        TtGamesGameProfile source = KnownProfiles.FirstOrDefault(
            profile => profile.Id.Equals(sourceProfileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown TT Games source profile '{sourceProfileId}'.", nameof(sourceProfileId));
        TtGamesGameProfile target = KnownProfiles.FirstOrDefault(
            profile => profile.Id.Equals(targetProfileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown TT Games target profile '{targetProfileId}'.", nameof(targetProfileId));

        bool sameGame = source.DisplayName.Equals(target.DisplayName, StringComparison.OrdinalIgnoreCase);
        bool sameEngine = source.EngineFamily == target.EngineFamily;
        var warnings = new List<string>();

        if (!sameGame)
            warnings.Add("The selected source and target profiles refer to different games; game-specific asset reuse cannot be assumed.");

        if (!sameEngine)
            warnings.Add($"Engine-family mismatch: source is {source.EngineFamily}, while target is {target.EngineFamily}. Direct asset reuse is unverified and target-specific conversion plus validation is required.");

        warnings.Add("Engine-family labels are research classifications, not proof that archive, model, texture, material or executable formats are interchangeable.");

        string assessment = !sameGame
            ? "Different game profiles; no direct porting compatibility is established."
            : !sameEngine
                ? "Same game across different engine variants; treat the source assets as requiring target-specific conversion and validation."
                : "Same game and engine-family classification; binary-format and runtime compatibility still require independent validation.";

        return new TtGamesPortingAssessment(source, target, sameGame, sameEngine, assessment, warnings);
    }

    public static string BuildSummary(TtGamesGameAnalysisReport report)
    {
        var text = new StringBuilder();
        text.AppendLine("TT GAMES RESOURCE ANALYSIS");
        text.AppendLine($"Files scanned: {report.FilesScanned:N0}");
        text.AppendLine($"Recognized resource files: {report.RecognizedFileCount:N0}");
        text.AppendLine($"Total scanned size: {FormatBytes(report.TotalBytes)}");
        text.AppendLine();
        text.AppendLine("Recognized extensions:");
        if (report.RecognizedTypes.Count == 0) text.AppendLine("  None detected.");
        foreach (TtGamesFileTypeCount item in report.RecognizedTypes)
            text.AppendLine($"  {item.Extension}: {item.Count:N0} file(s), {FormatBytes(item.TotalBytes)} — {item.Purpose}");
        text.AppendLine();
        text.AppendLine($"Unknown likely game resources: {report.UnknownLikelyGameFiles.Count:N0}");
        text.AppendLine("Known TT Games platform profiles (research catalog):");
        foreach (TtGamesGameProfile profile in report.CandidateProfiles)
            text.AppendLine($"  {profile.DisplayName} — {profile.Platform}, {profile.EngineFamily}. {profile.ConfidenceNote}");

        TtGamesGameProfile? lb3Source = report.CandidateProfiles.FirstOrDefault(profile => profile.Id == "lb3-ps4");
        TtGamesGameProfile? lb3Target = report.CandidateProfiles.FirstOrDefault(profile => profile.Id == "lb3-x360");
        if (lb3Source is not null && lb3Target is not null)
        {
            TtGamesPortingAssessment assessment = AssessPorting(lb3Source.Id, lb3Target.Id);
            text.AppendLine($"LEGO Batman 3 PS4 → Xbox 360 profile assessment: {assessment.Assessment}");
            foreach (string warning in assessment.Warnings)
                text.AppendLine($"  WARNING: {warning}");
        }

        text.AppendLine($"PS4 PKG headers inspected: {report.Ps4Packages?.Count ?? 0:N0}");
        foreach (Ps4PkgHeaderReport pkg in report.Ps4Packages ?? Array.Empty<Ps4PkgHeaderReport>())
        {
            text.AppendLine($"  {Path.GetFileName(pkg.SourcePath)} — {pkg.ContentId}, entries {pkg.EntryCount:N0} (mirror {pkg.EntryCountMirror:N0}), SC entries {pkg.ScEntryCount:N0}, PFS images {pkg.PfsImageCount:N0}");
            text.AppendLine($"    Content type: {pkg.ContentTypeName} (0x{pkg.ContentType:X}); package type: 0x{pkg.PackageType:X}; DRM type: 0x{pkg.DrmType:X}; flags: 0x{pkg.ContentFlags:X}");
            text.AppendLine($"    Body: 0x{pkg.BodyOffset:X} + 0x{pkg.BodySize:X}; content: 0x{pkg.ContentOffset:X} + 0x{pkg.ContentSize:X}");
            text.AppendLine($"    {pkg.Assessment}");
            text.AppendLine($"    Entry preview: {pkg.EntryPreview.Count:N0}; encrypted entries: {pkg.EncryptedEntryCount:N0}; invalid payload ranges: {pkg.InvalidEntryRangeCount:N0}");
            foreach (Ps4PkgEntryReport entry in pkg.EntryPreview)
                text.AppendLine($"      {entry.KnownName}: offset 0x{entry.Offset:X}, size 0x{entry.Size:X}, encrypted: {(entry.IsEncrypted ? "yes" : "no")}");
            foreach (string warning in pkg.Warnings) text.AppendLine($"    WARNING: {warning}");
        }
        text.AppendLine($"Readable standalone PARAM.SFO files inspected: {report.Ps4Metadata?.Count ?? 0:N0}");
        foreach (Ps4SfoReport sfo in report.Ps4Metadata ?? Array.Empty<Ps4SfoReport>())
        {
            text.AppendLine($"  {Path.GetFileName(sfo.SourcePath)} — {sfo.EntryCount:N0} metadata entries");
            Ps4TitleMetadata metadata = sfo.Metadata;
            text.AppendLine($"    Title: {metadata.Title ?? "Unavailable"}; title ID: {metadata.TitleId ?? "Unavailable"}");
            text.AppendLine($"    Content ID: {metadata.ContentId ?? "Unavailable"}; category: {metadata.Category ?? "Unavailable"}");
            text.AppendLine($"    App version: {metadata.ApplicationVersion ?? "Unavailable"}; version: {metadata.PackageVersion ?? "Unavailable"}; system version: {metadata.SystemVersion ?? "Unavailable"}");
            text.AppendLine($"    Content version: {metadata.ContentVersion ?? "Unavailable"}; app type: {metadata.ApplicationType?.ToString() ?? "Unavailable"} {metadata.ApplicationTypeName ?? ""}");
            foreach (var title in metadata.LocalizedTitles)
                text.AppendLine($"    {title.Key}: {title.Value}");
            foreach (string note in metadata.Notes) text.AppendLine($"    NOTE: {note}");
            foreach (Ps4SfoEntry entry in sfo.Entries.Where(entry =>
                         entry.Key is "TITLE" or "TITLE_ID" or "APP_VER" or "SYSTEM_VER" or "CATEGORY" or "CONTENT_ID"))
                text.AppendLine($"    {entry.Key} ({entry.Type}): {entry.Value}");
            foreach (string warning in sfo.Warnings) text.AppendLine($"    WARNING: {warning}");
        }
        text.AppendLine($"PKG/SFO metadata comparisons: {report.Ps4MetadataCorrelations?.Count ?? 0:N0}");
        text.AppendLine($"HDR files without a same-name DAT: {report.UnpairedHdrFiles?.Count ?? 0:N0}");
        foreach (string hdr in (report.UnpairedHdrFiles ?? Array.Empty<string>()).Take(50))
            text.AppendLine($"  {hdr}");
        foreach (Ps4MetadataCorrelation correlation in report.Ps4MetadataCorrelations ?? Array.Empty<Ps4MetadataCorrelation>())
            text.AppendLine($"  {correlation.PackageFile} ↔ {correlation.MetadataFile}: {correlation.Assessment}");
        text.AppendLine($"DAT archive candidates: {report.DatArchives.Count:N0}");
        foreach (TtGamesDatArchiveCandidate dat in report.DatArchives)
            text.AppendLine($"  {dat.RelativePath} — {FormatBytes(dat.SizeBytes)}, header [{dat.HeaderHex}], prefix SHA-256 (first up to 64 KiB): {dat.PrefixSha256}, HDR companion: {(dat.HasSameNameHdrCompanion ? "yes" : "no")}");
        foreach (TtGamesDatArchiveCandidate dat in report.DatArchives)
        {
            text.AppendLine($"    Structure: {dat.StructuralAssessment}");
            if (dat.PhysicalRecords is { Count: > 0 } records)
            {
                text.AppendLine($"    CC4 physical record metadata: {records.Count:N0} retained; {dat.PhysicalRecordsOmitted:N0} omitted.");
                foreach (TtGamesDatPhysicalRecord record in records.Take(8))
                {
                    text.AppendLine(
                        $"      Record {record.Index:N0}: DAT offset 0x{record.PayloadOffset:X}, stored {FormatBytes(record.StoredSize)}, unpacked {FormatBytes(record.UnpackedSize)}, compressed: {(record.IsCompressed ? "yes" : "no")}, within DAT bounds: {(record.IsWithinDatBounds ? "yes" : "no")}");
                }
                if (records.Count > 8)
                    text.AppendLine($"      ... {records.Count - 8:N0} additional retained record(s) are available in the JSON report.");
            }
            else if (dat.PhysicalRecordsOmitted > 0)
            {
                text.AppendLine($"    CC4 physical record metadata: {dat.PhysicalRecordsOmitted:N0} records omitted from the report preview.");
            }
        }
        if (report.SourceAssetInventory is { } sourceInventory)
        {
            int verified = sourceInventory.Files.Count(item =>
                item.Evidence == SourceAssetEvidence.SignatureVerified);
            int mismatched = sourceInventory.Files.Count(item =>
                item.Evidence == SourceAssetEvidence.SignatureExtensionMismatch);
            int candidates = sourceInventory.Files.Count(item =>
                item.Evidence == SourceAssetEvidence.ExtensionCandidate);
            int malformed = sourceInventory.Files.Count(item =>
                item.Evidence == SourceAssetEvidence.MalformedSignature);
            int unknownFormats = sourceInventory.Files.Count(item =>
                item.Evidence == SourceAssetEvidence.Unknown);
            text.AppendLine($"Source signature inventory: {sourceInventory.FilesClassified:N0} files, {FormatBytes(sourceInventory.TotalBytes)} declared size.");
            text.AppendLine($"  Verified signatures: {verified:N0}; extension mismatches: {mismatched:N0}; extension-only candidates: {candidates:N0}; malformed signatures: {malformed:N0}; unknown: {unknownFormats:N0}.");
            foreach (var group in sourceInventory.Files
                         .Where(item => item.HasVerifiedFormatSignature)
                         .GroupBy(item => item.FormatId)
                         .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                text.AppendLine($"  {group.Key}: {group.Count():N0} signature-identified file(s).");
            foreach (string warning in sourceInventory.Warnings)
                text.AppendLine($"  WARNING: {warning}");

            foreach (SourceAssetEvidence evidence in new[]
                     {
                         SourceAssetEvidence.SignatureExtensionMismatch,
                         SourceAssetEvidence.MalformedSignature,
                         SourceAssetEvidence.ExtensionCandidate
                     })
            {
                var examples = sourceInventory.Files
                    .Where(item => item.Evidence == evidence)
                    .Take(12)
                    .ToArray();
                if (examples.Length == 0)
                    continue;

                text.AppendLine($"  {evidence} file examples (up to 12):");
                foreach (SourceAssetClassification item in examples)
                {
                    string displayPath = string.IsNullOrWhiteSpace(item.RelativePath)
                        ? item.FileName
                        : item.RelativePath;
                    text.AppendLine($"    {displayPath} — {item.FormatId}: {item.Assessment}");
                }
            }
        }
        text.AppendLine($"Scan warnings: {report.Warnings.Count:N0}");
        text.AppendLine();
        text.AppendLine("IMPORTANT: DAT/HDR inspection is bounded metadata triage only. It does not parse/decrypt archives or their payloads, prove a game identity, or establish platform compatibility.");
        return text.ToString();
    }

    private static bool LooksLikeGameResourcePath(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Length > 1 &&
               (extension.Equals(".bin", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".dat", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".fpk", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".pac", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".tex", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".cmo", StringComparison.OrdinalIgnoreCase));
    }

    private static string MakeRelative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    private static void RejectReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The selected game folder is a reparse point.");
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }
}
