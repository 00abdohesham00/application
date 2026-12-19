namespace PortingStudio.Services;

public sealed record Ps4TitleMetadata(
    string? Title, string? TitleId, string? ContentId, string? Category,
    string? ApplicationVersion, string? PackageVersion, string? SystemVersion,
    IReadOnlyDictionary<string, string> LocalizedTitles, IReadOnlyList<string> Notes,
    string? ContentVersion = null, uint? ApplicationType = null, string? ApplicationTypeName = null,
    uint? SystemVersionRaw = null, string? SystemVersionDisplay = null,
    uint? SystemRootVersionRaw = null, string? SystemRootVersionDisplay = null);

/// <summary>Interprets common SFO fields without inferring missing identity or version values.</summary>
public static class Ps4SfoMetadataInterpreter
{
    public static Ps4TitleMetadata Interpret(Ps4SfoReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var notes = new List<string>();
        var groups = report.Entries.GroupBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        string? Text(string key, bool allowInteger = false)
        {
            if (!groups.TryGetValue(key, out var entries)) return null;
            if (entries.Length != 1 || (entries[0].Type != "string" && !(allowInteger && entries[0].Type == "integer")))
            {
                notes.Add($"{key} is ambiguous or is not a string and was not interpreted.");
                return null;
            }
            return string.IsNullOrWhiteSpace(entries[0].Value) ? null : entries[0].Value;
        }

        var localized = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in groups.Keys.Where(key => key.Length == 8 &&
                     key.StartsWith("TITLE_", StringComparison.Ordinal) &&
                     char.IsAsciiDigit(key[6]) && char.IsAsciiDigit(key[7])))
        {
            string? value = Text(key);
            if (value is not null) localized.Add(key, value);
        }
        string? title = Text("TITLE");
        string? titleId = Text("TITLE_ID");
        string? contentId = Text("CONTENT_ID");
        string? category = Text("CATEGORY");
        string? appVersion = Text("APP_VER");
        string? version = Text("VERSION");
        string? systemVersion = Text("SYSTEM_VER", allowInteger: true);
        uint? systemVersionRaw = groups.TryGetValue("SYSTEM_VER", out var systemEntries) &&
            systemEntries.Length == 1 && systemEntries[0].Type == "integer" &&
            uint.TryParse(systemVersion, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out uint parsedSystemVersion)
                ? parsedSystemVersion : null;
        string? systemVersionDisplay = systemVersionRaw is > 0 && (systemVersionRaw.Value >> 16) != 0
            ? $"{(systemVersionRaw.Value >> 24) & 0xFF}.{((systemVersionRaw.Value >> 16) & 0xFF).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)}"
            : null;
        string? systemRootVersion = Text("SYSTEM_ROOT_VER", allowInteger: true);
        uint? systemRootVersionRaw = groups.TryGetValue("SYSTEM_ROOT_VER", out var rootSystemEntries) &&
            rootSystemEntries.Length == 1 && rootSystemEntries[0].Type == "integer" &&
            uint.TryParse(systemRootVersion, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out uint parsedRootSystemVersion)
                ? parsedRootSystemVersion : null;
        string? systemRootVersionDisplay = systemRootVersionRaw is > 0 && (systemRootVersionRaw.Value >> 16) != 0
            ? $"{(systemRootVersionRaw.Value >> 24) & 0xFF}.{((systemRootVersionRaw.Value >> 16) & 0xFF).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)}"
            : null;
        string? appTypeText = Text("APP_TYPE", allowInteger: true);
        uint? appType = groups.TryGetValue("APP_TYPE", out var appEntries) && appEntries.Length == 1 &&
            appEntries[0].Type == "integer" && uint.TryParse(appTypeText, out uint parsedType) ? parsedType : null;
        string? appTypeName = appType switch
        {
            0 => "Not specified", 1 => "Paid standalone full app", 2 => "Upgradable app",
            3 => "Demo app", 4 => "Freemium app", _ => null
        };
        string? contentVersion = Text("CONTENT_VER");
        return new(title, titleId, contentId, category, appVersion, version, systemVersion,
            localized, notes.AsReadOnly(), contentVersion, appType, appTypeName,
            systemVersionRaw, systemVersionDisplay, systemRootVersionRaw, systemRootVersionDisplay);
    }
}
