using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Ps4PkgExtractedMetadataEntry(
    uint EntryId,
    string RelativePath,
    long SizeBytes,
    string Sha256);

public sealed record Ps4PkgSkippedMetadataEntry(
    uint EntryId,
    string EntryName,
    string Reason);

public sealed record Ps4PkgMetadataExtractionReport(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string SourceFileName,
    string ContentId,
    int EntriesExamined,
    long BytesWritten,
    IReadOnlyList<Ps4PkgExtractedMetadataEntry> ExtractedEntries,
    IReadOnlyList<Ps4PkgSkippedMetadataEntry> SkippedEntries,
    IReadOnlyList<string> Limitations);

public sealed record Ps4PkgMetadataExtractionResult(
    string OutputRoot,
    string ReportPath,
    Ps4PkgMetadataExtractionReport Report);

/// <summary>
/// Extracts only a conservative allowlist of known plaintext metadata entries
/// from a PS4 PKG. Encrypted entries and the PFS image are never decrypted or
/// opened. This is not a game-content extractor.
/// </summary>
public sealed class Ps4PkgUnencryptedMetadataExtractor
{
    public const string ReportFileName = "portingstudio-pkg-metadata-extraction.json";
    private const long MaximumEntryBytes = 256L * 1024 * 1024;
    private const long MaximumTotalBytes = 1024L * 1024 * 1024;
    private const int CopyBufferSize = 128 * 1024;

    private static readonly IReadOnlyDictionary<uint, string> PlaintextFileEntries =
        new Dictionary<uint, string>
        {
            [0x1000] = "param.sfo",
            [0x1001] = "playgo-chunk.dat",
            [0x1002] = "playgo-chunk.sha",
            [0x1003] = "playgo-manifest.xml",
            [0x1004] = "pronunciation.xml",
            [0x1005] = "pronunciation.sig",
            [0x1008] = "app/playgo-chunk.dat",
            [0x1009] = "app/playgo-chunk.sha",
            [0x100A] = "app/playgo-manifest.xml",
            [0x1200] = "icon0.png",
            [0x1220] = "pic0.png",
            [0x1240] = "snd0.at9",
            [0x1260] = "changeinfo/changeinfo.xml",
            [0x1280] = "icon0.dds",
            [0x12A0] = "pic0.dds",
            [0x1400] = "trophy/trophy00.trp"
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly Ps4PkgHeaderInspector _inspector;

    public Ps4PkgUnencryptedMetadataExtractor(Ps4PkgHeaderInspector? inspector = null)
        => _inspector = inspector ?? new Ps4PkgHeaderInspector();

    public Ps4PkgMetadataExtractionResult Extract(
        string pkgPath,
        string outputRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(pkgPath);
        string output = Path.GetFullPath(outputRoot);
        if (!File.Exists(source))
            throw new FileNotFoundException("PS4 PKG source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PS4 PKG source");
        string? outputParent = Path.GetDirectoryName(output);
        if (string.IsNullOrEmpty(outputParent))
            throw new InvalidOperationException("The metadata output directory must have a parent folder.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "PKG metadata output parent");

        Ps4PkgHeaderReport header = _inspector.Inspect(source, cancellationToken);
        IReadOnlyList<Ps4PkgEntryReport> entries = _inspector.ReadEntries(source, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(output);
        FileSystemPathSafety.RejectReparsePoints(outputParent, "PKG metadata output parent");
        FileSystemPathSafety.RejectReparsePoints(output, "PKG metadata output directory");
        if (Directory.EnumerateFileSystemEntries(output).Any())
            throw new IOException("Choose a new or empty output folder. Existing files will never be overwritten.");

        // Stage beside the destination so publication never crosses volumes.
        string stagingRoot = Path.Combine(
            outputParent, ".PortingStudio-PkgMetadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        FileSystemPathSafety.RejectReparsePoints(stagingRoot, "PKG metadata staging directory");
        var extracted = new List<Ps4PkgExtractedMetadataEntry>();
        var skipped = new List<Ps4PkgSkippedMetadataEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var committed = new List<string>();
        var createdOutputDirectories = new List<string>();
        long totalBytes = 0;

        try
        {
            using var sourceStream = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                CopyBufferSize, FileOptions.RandomAccess);

            // Revalidate the header and complete entry table while the source handle
            // is open with read-only sharing. This closes the gap between the initial
            // inspection and the actual payload copy: another process cannot replace
            // the package contents with a writable handle during extraction.
            Ps4PkgHeaderReport lockedHeader = _inspector.Inspect(source, cancellationToken);
            IReadOnlyList<Ps4PkgEntryReport> lockedEntries =
                _inspector.ReadEntries(source, cancellationToken);
            if (lockedHeader.ActualPackageSize != header.ActualPackageSize ||
                lockedHeader.ContentId != header.ContentId ||
                lockedHeader.EntryCount != header.EntryCount ||
                lockedHeader.EntryTableOffset != header.EntryTableOffset ||
                lockedHeader.BodyOffset != header.BodyOffset ||
                lockedHeader.BodySize != header.BodySize ||
                !entries.SequenceEqual(lockedEntries))
            {
                throw new IOException(
                    "The PS4 PKG header or entry table changed before extraction acquired its read-only source handle.");
            }

            foreach (Ps4PkgEntryReport entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (entry.IsEncrypted)
                {
                    skipped.Add(new Ps4PkgSkippedMetadataEntry(
                        entry.Id, entry.KnownName,
                        "Entry is marked encrypted. Decryption is not attempted."));
                    continue;
                }

                if (!PlaintextFileEntries.TryGetValue(entry.Id, out string? relativePath))
                {
                    skipped.Add(new Ps4PkgSkippedMetadataEntry(
                        entry.Id, entry.KnownName,
                        "Entry is not in the conservative plaintext metadata allowlist."));
                    continue;
                }

                if (entry.Size == 0)
                {
                    skipped.Add(new Ps4PkgSkippedMetadataEntry(
                        entry.Id, entry.KnownName, "Entry is empty."));
                    continue;
                }

                if (entry.Size > MaximumEntryBytes)
                {
                    skipped.Add(new Ps4PkgSkippedMetadataEntry(
                        entry.Id, entry.KnownName,
                        $"Entry exceeds the {MaximumEntryBytes / (1024 * 1024)} MiB per-file extraction limit."));
                    continue;
                }

                if (totalBytes > MaximumTotalBytes - entry.Size)
                {
                    skipped.Add(new Ps4PkgSkippedMetadataEntry(
                        entry.Id, entry.KnownName,
                        $"Entry would exceed the {MaximumTotalBytes / (1024 * 1024)} MiB aggregate extraction limit."));
                    continue;
                }

                if (!seenPaths.Add(relativePath))
                    throw new InvalidDataException(
                        $"PKG contains duplicate entries targeting '{relativePath}'; extraction was stopped.");

                string stagedPath = SafePath(stagingRoot, relativePath);
                string? stagedDirectory = Path.GetDirectoryName(stagedPath);
                if (string.IsNullOrEmpty(stagedDirectory))
                    throw new InvalidDataException("A whitelisted metadata entry has no valid output directory.");
                Directory.CreateDirectory(stagedDirectory);
                FileSystemPathSafety.RejectReparsePoints(stagedDirectory, "Staged PKG metadata directory");

                string hash = CopyAndHash(
                    sourceStream, entry.Offset, entry.Size, stagedPath, cancellationToken);
                totalBytes = checked(totalBytes + entry.Size);
                extracted.Add(new Ps4PkgExtractedMetadataEntry(
                    entry.Id, relativePath, entry.Size, hash));
            }

            var report = new Ps4PkgMetadataExtractionReport(
                SchemaVersion: 1,
                CreatedUtc: DateTimeOffset.UtcNow,
                SourceFileName: Path.GetFileName(source),
                ContentId: header.ContentId,
                EntriesExamined: entries.Count,
                BytesWritten: totalBytes,
                ExtractedEntries: extracted.AsReadOnly(),
                SkippedEntries: skipped.AsReadOnly(),
                Limitations:
                [
                    "Only explicitly allowlisted plaintext PKG metadata entries are copied.",
                    "Encrypted entries are skipped; no keys are derived and no decryption is attempted.",
                    "The signed/encrypted PFS image and nested PFSC payload are not opened or extracted.",
                    "This does not decode proprietary game models, textures, materials, animation, or executable resources."
                ]);

            string stagedReportPath = Path.Combine(stagingRoot, ReportFileName);
            using (var reportStream = new FileStream(
                stagedReportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(reportStream, report, JsonOptions);
                reportStream.Flush(flushToDisk: true);
            }

            Ps4PkgMetadataVerificationReport stagedVerification =
                new Ps4PkgMetadataExtractionVerifier().Verify(stagingRoot, cancellationToken);
            if (!stagedVerification.IsValid)
                throw new InvalidDataException(
                    "Staged PKG metadata extraction failed read-back verification: " +
                    string.Join("; ", stagedVerification.Issues.Take(8)));

            cancellationToken.ThrowIfCancellationRequested();
            string[] stagedFiles = Directory.EnumerateFiles(
                stagingRoot, "*", SearchOption.AllDirectories).ToArray();
            foreach (string stagedFile in stagedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(stagingRoot, stagedFile);
                string destination = SafePath(output, relative);
                string? destinationDirectory = Path.GetDirectoryName(destination);
                if (string.IsNullOrEmpty(destinationDirectory))
                    throw new InvalidDataException("A staged metadata file has no valid destination directory.");
                if (!Directory.Exists(destinationDirectory))
                {
                    Directory.CreateDirectory(destinationDirectory);
                    createdOutputDirectories.Add(destinationDirectory);
                }
                FileSystemPathSafety.RejectReparsePoints(destinationDirectory, "PKG metadata destination directory");
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new IOException($"Refusing to overwrite PKG metadata output: {relative}");
                File.Move(stagedFile, destination);
                committed.Add(destination);
            }

            string reportPath = Path.Combine(output, ReportFileName);
            return new Ps4PkgMetadataExtractionResult(output, reportPath, report);
        }
        catch
        {
            foreach (string file in committed.AsEnumerable().Reverse())
            {
                try { if (File.Exists(file)) File.Delete(file); }
                catch { /* preserve the original extraction failure */ }
            }
            foreach (string directory in createdOutputDirectories.AsEnumerable().Reverse())
            {
                try
                {
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory, false);
                }
                catch { /* preserve the original extraction failure */ }
            }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(stagingRoot)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingRoot, "PS4 metadata extraction staging cleanup"); }
            catch { /* temporary cleanup must not hide the extraction result */ }
        }
    }

    private static string CopyAndHash(
        FileStream source,
        uint offset,
        uint size,
        string destination,
        CancellationToken cancellationToken)
    {
        source.Position = offset;
        using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            CopyBufferSize, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[CopyBufferSize];
        long remaining = size;

        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requested = (int)Math.Min(buffer.Length, remaining);
            int read = source.Read(buffer, 0, requested);
            if (read == 0)
                throw new EndOfStreamException("PKG entry payload ended before its declared size.");
            output.Write(buffer, 0, read);
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        output.Flush(flushToDisk: true);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string SafePath(string root, string relative)
    {
        if (Path.IsPathRooted(relative))
            throw new InvalidOperationException("Rooted PKG metadata output path rejected.");
        string full = Path.GetFullPath(Path.Combine(root, relative));
        string rootFull = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("PKG metadata output path escapes the staging/output root.");
        return full;
    }
}
