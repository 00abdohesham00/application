namespace PortingStudio.Services;

public sealed record Ps4PkgFingerprintEntryChange(
    uint EntryId, string EntryName, string Change,
    IReadOnlyList<Ps4PkgEntryFingerprint> Before,
    IReadOnlyList<Ps4PkgEntryFingerprint> After,
    string Explanation);

public sealed record Ps4PkgFingerprintComparisonReport(
    int SchemaVersion, string BeforePackage, string BeforeContentId,
    string AfterPackage, string AfterContentId, int EntryIdsCompared,
    int UnchangedEntries, int ChangedEntries, int AddedEntries,
    int RemovedEntries, int AmbiguousEntries,
    IReadOnlyList<Ps4PkgFingerprintEntryChange> Changes,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Compares bounded raw-entry fingerprint inventories. Matching is by PKG
/// entry ID; duplicate IDs are reported as ambiguous rather than guessed.
/// Payloads are never decoded or decrypted.
/// </summary>
public sealed class Ps4PkgFingerprintComparisonService
{
    private const int MaximumEntries = Ps4PkgEntryFingerprintService.MaximumEntries;
    private const long MaximumAggregateBytes = Ps4PkgEntryFingerprintService.MaximumAggregateBytes;

    public Ps4PkgFingerprintComparisonReport Compare(
        Ps4PkgFingerprintReport before, Ps4PkgFingerprintReport after,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        cancellationToken.ThrowIfCancellationRequested();
        Validate(before, "before");
        Validate(after, "after");

        var beforeGroups = before.Entries.GroupBy(entry => entry.EntryId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var afterGroups = after.Entries.GroupBy(entry => entry.EntryId)
            .ToDictionary(group => group.Key, group => group.ToArray());
        uint[] ids = beforeGroups.Keys.Concat(afterGroups.Keys).Distinct().Order().ToArray();
        var changes = new List<Ps4PkgFingerprintEntryChange>(ids.Length);
        int unchanged = 0, changed = 0, added = 0, removed = 0, ambiguous = 0;

        foreach (uint id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            beforeGroups.TryGetValue(id, out Ps4PkgEntryFingerprint[]? oldEntries);
            afterGroups.TryGetValue(id, out Ps4PkgEntryFingerprint[]? newEntries);
            oldEntries ??= Array.Empty<Ps4PkgEntryFingerprint>();
            newEntries ??= Array.Empty<Ps4PkgEntryFingerprint>();
            string name = newEntries.FirstOrDefault()?.EntryName ??
                oldEntries.FirstOrDefault()?.EntryName ?? $"entry-id-0x{id:X4}";

            if (oldEntries.Length > 1 || newEntries.Length > 1)
            {
                ambiguous++;
                changes.Add(new(id, name, "Ambiguous", oldEntries, newEntries,
                    "At least one package contains duplicate records with this entry ID. The service will not guess which records correspond."));
            }
            else if (oldEntries.Length == 0)
            {
                added++;
                changes.Add(new(id, name, "Added", oldEntries, newEntries,
                    "This entry ID appears only in the after-package inventory."));
            }
            else if (newEntries.Length == 0)
            {
                removed++;
                changes.Add(new(id, name, "Removed", oldEntries, newEntries,
                    "This entry ID appears only in the before-package inventory."));
            }
            else if (oldEntries[0].Size == newEntries[0].Size &&
                     string.Equals(oldEntries[0].RawPayloadSha256, newEntries[0].RawPayloadSha256, StringComparison.OrdinalIgnoreCase) &&
                     oldEntries[0].IsEncrypted == newEntries[0].IsEncrypted &&
                     string.Equals(oldEntries[0].EntryName, newEntries[0].EntryName, StringComparison.Ordinal))
            {
                unchanged++;
                changes.Add(new(id, name, "Unchanged", oldEntries, newEntries,
                    "Stored entry name, payload size, SHA-256 and encryption flag match. File offsets may differ."));
            }
            else
            {
                changed++;
                string reason = !string.Equals(oldEntries[0].EntryName, newEntries[0].EntryName, StringComparison.Ordinal)
                    ? "The entry name/label differs between reports."
                    : "Stored payload size, SHA-256 or encryption flag differs.";
                changes.Add(new(id, name, "Changed", oldEntries, newEntries,
                    reason + " This does not identify the semantic meaning of the change."));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new Ps4PkgFingerprintComparisonReport(
            1, before.SourceFileName, before.ContentId, after.SourceFileName, after.ContentId,
            ids.Length, unchanged, changed, added, removed, ambiguous, changes.AsReadOnly(),
            [
                "Comparison matches entries by numeric PKG entry ID; duplicate IDs are marked ambiguous.",
                "SHA-256 values describe raw stored payload bytes, including ciphertext where present.",
                "A changed hash does not explain the semantic meaning of the change.",
                "Matching raw hashes do not prove package authenticity, compatibility, or runtime behavior.",
                "Offsets are intentionally ignored because package layout can change between builds.",
                "Content IDs are reported for context but are not used to block comparison; compare only packages you intend to analyze together."
            ]);
    }

    private static void Validate(Ps4PkgFingerprintReport report, string label)
    {
        if (report.SchemaVersion != 1 || report.Entries is null ||
            report.Entries.Count > MaximumEntries || report.EntryCount != report.Entries.Count ||
            report.SourceLength < 0 || report.BytesHashed < 0 || report.BytesHashed > MaximumAggregateBytes ||
            report.EncryptedEntryCount < 0 || report.EncryptedEntryCount > report.EntryCount ||
            string.IsNullOrWhiteSpace(report.SourceFileName) ||
            !string.Equals(Path.GetFileName(report.SourceFileName), report.SourceFileName, StringComparison.Ordinal) ||
            report.SourceFileName.Length > 260 || report.SourceFileName.Any(char.IsControl) ||
            report.ContentId is null || report.ContentId.Length > 64 ||
            report.ContentId.Any(char.IsControl) ||
            report.Limitations is null || report.Limitations.Count is < 1 or > 16 ||
            report.Limitations.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 2048))
            throw new InvalidDataException($"The {label} PKG fingerprint inventory has an unsupported schema or invalid summary metadata.");

        long bytes = 0;
        int encrypted = 0;
        foreach (Ps4PkgEntryFingerprint? entry in report.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.EntryName) ||
                entry.EntryName.Length > 256 || entry.EntryName.Any(char.IsControl) ||
                entry.RawPayloadSha256 is null || entry.RawPayloadSha256.Length != 64 ||
                !entry.RawPayloadSha256.All(Uri.IsHexDigit) ||
                (ulong)entry.Offset + entry.Size > (ulong)report.SourceLength)
                throw new InvalidDataException($"The {label} PKG fingerprint inventory contains an invalid entry.");
            bytes = checked(bytes + entry.Size);
            if (bytes > MaximumAggregateBytes)
                throw new InvalidDataException($"The {label} PKG fingerprint inventory exceeds the aggregate byte limit.");
            if (entry.IsEncrypted) encrypted++;
        }
        if (bytes != report.BytesHashed || encrypted != report.EncryptedEntryCount)
            throw new InvalidDataException($"The {label} PKG fingerprint summary does not match its entry records.");
    }
}
