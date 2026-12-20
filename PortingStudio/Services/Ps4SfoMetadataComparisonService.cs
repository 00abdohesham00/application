namespace PortingStudio.Services;

public sealed record Ps4SfoMetadataFieldChange(
    string Field, string Before, string After);

public sealed record Ps4SfoEntryChange(
    string Key, string Change,
    IReadOnlyList<Ps4SfoEntry> Before,
    IReadOnlyList<Ps4SfoEntry> After);

public sealed record Ps4SfoMetadataComparisonReport(
    string BeforeSourceFileName,
    string AfterSourceFileName,
    string BeforeSourceSha256,
    string AfterSourceSha256,
    IReadOnlyList<Ps4SfoMetadataFieldChange> FieldChanges,
    IReadOnlyList<Ps4SfoEntryChange> EntryChanges,
    int EntriesUnchanged,
    int EntriesChanged,
    int EntriesAdded,
    int EntriesRemoved,
    int EntriesAmbiguous);

/// <summary>
/// Compares two saved PARAM.SFO metadata reports. Duplicate SFO keys are
/// classified as ambiguous rather than matched by guesswork.
/// </summary>
public sealed class Ps4SfoMetadataComparisonService
{
    public Ps4SfoMetadataComparisonReport CompareSavedReports(
        string beforeReportPath,
        string afterReportPath,
        CancellationToken cancellationToken = default)
    {
        var files = new Ps4SfoMetadataReportFileService();
        Ps4SfoMetadataExportReport before = files.Read(beforeReportPath, cancellationToken);
        Ps4SfoMetadataExportReport after = files.Read(afterReportPath, cancellationToken);
        return Compare(before, after, cancellationToken);
    }

    public Ps4SfoMetadataComparisonReport Compare(
        Ps4SfoMetadataExportReport before,
        Ps4SfoMetadataExportReport after,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        cancellationToken.ThrowIfCancellationRequested();

        var fields = new List<Ps4SfoMetadataFieldChange>();
        AddField(fields, "Title", before.Metadata.Title, after.Metadata.Title);
        AddField(fields, "Title ID", before.Metadata.TitleId, after.Metadata.TitleId);
        AddField(fields, "Content ID", before.Metadata.ContentId, after.Metadata.ContentId);
        AddField(fields, "Category", before.Metadata.Category, after.Metadata.Category);
        AddField(fields, "Application version", before.Metadata.ApplicationVersion, after.Metadata.ApplicationVersion);
        AddField(fields, "Package version", before.Metadata.PackageVersion, after.Metadata.PackageVersion);
        AddField(fields, "Content version", before.Metadata.ContentVersion, after.Metadata.ContentVersion);
        AddField(fields, "Required system version", before.Metadata.SystemVersionDisplay ?? before.Metadata.SystemVersion,
            after.Metadata.SystemVersionDisplay ?? after.Metadata.SystemVersion);
        AddField(fields, "Required system version raw", before.Metadata.SystemVersionRaw?.ToString("X8"),
            after.Metadata.SystemVersionRaw?.ToString("X8"));
        AddField(fields, "Required root system version", before.Metadata.SystemRootVersionDisplay,
            after.Metadata.SystemRootVersionDisplay);
        AddField(fields, "Required root system version raw", before.Metadata.SystemRootVersionRaw?.ToString("X8"),
            after.Metadata.SystemRootVersionRaw?.ToString("X8"));
        AddField(fields, "Application type", before.Metadata.ApplicationTypeName, after.Metadata.ApplicationTypeName);
        AddField(fields, "Application type code", before.Metadata.ApplicationType?.ToString(),
            after.Metadata.ApplicationType?.ToString());

        foreach (string key in before.Metadata.LocalizedTitles.Keys
                     .Union(after.Metadata.LocalizedTitles.Keys, StringComparer.Ordinal)
                     .OrderBy(key => key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            before.Metadata.LocalizedTitles.TryGetValue(key, out string? beforeTitle);
            after.Metadata.LocalizedTitles.TryGetValue(key, out string? afterTitle);
            AddField(fields, $"Localized title {key}", beforeTitle, afterTitle);
        }

        var beforeGroups = before.Entries.GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var afterGroups = after.Entries.GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var entryChanges = new List<Ps4SfoEntryChange>();
        int unchanged = 0, changed = 0, added = 0, removed = 0, ambiguous = 0;
        foreach (string key in beforeGroups.Keys.Union(afterGroups.Keys, StringComparer.Ordinal)
                     .OrderBy(key => key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            beforeGroups.TryGetValue(key, out Ps4SfoEntry[]? beforeEntries);
            afterGroups.TryGetValue(key, out Ps4SfoEntry[]? afterEntries);
            beforeEntries ??= [];
            afterEntries ??= [];

            string classification;
            if (beforeEntries.Length > 1 || afterEntries.Length > 1)
            {
                classification = "Ambiguous";
                ambiguous++;
            }
            else if (beforeEntries.Length == 0)
            {
                classification = "Added";
                added++;
            }
            else if (afterEntries.Length == 0)
            {
                classification = "Removed";
                removed++;
            }
            else if (beforeEntries[0] == afterEntries[0])
            {
                classification = "Unchanged";
                unchanged++;
            }
            else
            {
                classification = "Changed";
                changed++;
            }

            entryChanges.Add(new Ps4SfoEntryChange(
                key, classification, beforeEntries, afterEntries));
        }

        return new Ps4SfoMetadataComparisonReport(
            before.SourceFileName, after.SourceFileName,
            before.SourceSha256, after.SourceSha256,
            fields.AsReadOnly(), entryChanges.AsReadOnly(),
            unchanged, changed, added, removed, ambiguous);
    }

    private static void AddField(
        ICollection<Ps4SfoMetadataFieldChange> changes,
        string field,
        string? before,
        string? after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
            changes.Add(new Ps4SfoMetadataFieldChange(
                field, before ?? "(not declared)", after ?? "(not declared)"));
    }
}
