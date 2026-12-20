using System.Collections.ObjectModel;

namespace PortingStudio.Services;

public sealed record Ps4PkgSourceIntakeReport(
    Ps4PkgHeaderReport Header,
    IReadOnlyList<Ps4PkgEntryReport> Entries,
    Ps4TitleMetadata? TitleMetadata,
    int PlaintextEntryCount,
    int EncryptedEntryCount,
    IReadOnlyDictionary<string, int> EntryFamilies,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Combines bounded PKG structure inspection, complete entry inventory and
/// allowlisted plaintext PARAM.SFO interpretation into one source-intake result.
/// It never decrypts content or opens the PFS image.
/// </summary>
public sealed class Ps4PkgSourceIntakeService
{
    private readonly Ps4PkgHeaderInspector _headerInspector;
    private readonly Ps4PkgUnencryptedMetadataExtractor _metadataExtractor;
    private readonly Ps4SfoInspector _sfoInspector;

    public Ps4PkgSourceIntakeService(
        Ps4PkgHeaderInspector? headerInspector = null,
        Ps4PkgUnencryptedMetadataExtractor? metadataExtractor = null,
        Ps4SfoInspector? sfoInspector = null)
    {
        _headerInspector = headerInspector ?? new Ps4PkgHeaderInspector();
        _metadataExtractor = metadataExtractor ?? new Ps4PkgUnencryptedMetadataExtractor(_headerInspector);
        _sfoInspector = sfoInspector ?? new Ps4SfoInspector();
    }

    public Ps4PkgSourceIntakeReport Inspect(
        string pkgPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        cancellationToken.ThrowIfCancellationRequested();

        Ps4PkgHeaderReport header = _headerInspector.Inspect(pkgPath, cancellationToken);
        IReadOnlyList<Ps4PkgEntryReport> entries = _headerInspector.ReadEntries(pkgPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>(header.Warnings);
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(), "PortingStudio-PkgIntake-" + Guid.NewGuid().ToString("N"));
        Ps4TitleMetadata? metadata = null;

        try
        {
            // Reuse the application's conservative, transactional metadata
            // extractor instead of introducing a second PKG payload-copy path.
            Ps4PkgMetadataExtractionResult extraction =
                _metadataExtractor.Extract(pkgPath, temporaryRoot, cancellationToken);
            string sfoPath = Path.Combine(extraction.OutputRoot, "param.sfo");
            if (File.Exists(sfoPath))
            {
                try
                {
                    Ps4SfoReport sfo = _sfoInspector.Inspect(sfoPath, cancellationToken);
                    metadata = sfo.Metadata;
                    warnings.AddRange(sfo.Warnings.Select(w => "PARAM.SFO: " + w));
                    warnings.AddRange(metadata.Notes.Select(n => "PARAM.SFO: " + n));

                    if (metadata.ContentId is not null &&
                        !string.Equals(metadata.ContentId, header.ContentId, StringComparison.Ordinal))
                        warnings.Add("PARAM.SFO CONTENT_ID differs from the PKG header content ID.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
                {
                    warnings.Add("PARAM.SFO was extracted but could not be interpreted: " + ex.Message);
                }
            }
            else
            {
                warnings.Add("No allowlisted plaintext PARAM.SFO entry was available; title identity remains unknown.");
            }
        }
        finally
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDeleteTemporaryDirectory(temporaryRoot);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var families = entries
            .GroupBy(entry =>
            {
                string extension = Path.GetExtension(entry.KnownName);
                return string.IsNullOrEmpty(extension) ? "[no extension]" : extension.ToLowerInvariant();
            }, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        return new Ps4PkgSourceIntakeReport(
            header,
            entries,
            metadata,
            entries.Count(entry => !entry.IsEncrypted),
            entries.Count(entry => entry.IsEncrypted),
            new ReadOnlyDictionary<string, int>(families),
            warnings.AsReadOnly(),
            new[]
            {
                "Only the public PKG header and bounded entry table were inventoried.",
                "PARAM.SFO is interpreted only when present as an allowlisted plaintext entry.",
                "Encrypted entries and the PFS image are not decrypted, mounted, or extracted.",
                "A title ID or title name is metadata evidence, not proof of engine generation or resource-format compatibility.",
                "No executable, signature, DRM, or runtime compatibility operation is performed."
            });
    }

    private static void TryDeleteTemporaryDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;

        try
        {
            FileSystemPathSafety.RejectReparsePoints(path, "Temporary PKG intake directory");
            Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
