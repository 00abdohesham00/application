using PortingStudio.Services;

static Ps4SfoEntry StringEntry(string key, string value) => new(key, 0x0204,
    (uint)(value.Length + 1), (uint)(value.Length + 1), "string", value);

var report = new Ps4SfoReport("fixture.sfo", 0x101, 7,
    [StringEntry("TITLE", "Example"), StringEntry("TITLE_01", "Localized"),
     StringEntry("CONTENT_ID", "CONTENT-A"), StringEntry("APP_VER", "01.00"),
     new("APP_TYPE", 0x0404, 4, 4, "integer", "3"),
     new("SYSTEM_VER", 0x0404, 4, 4, "integer", "123"), StringEntry("TITLE_ID", "CUSA00001")], []);
var metadata = report.Metadata;
if (metadata.Title != "Example" || metadata.LocalizedTitles["TITLE_01"] != "Localized" ||
    metadata.ContentId != "CONTENT-A" || metadata.ApplicationTypeName != "Demo app" ||
    metadata.SystemVersion != "123" || metadata.ApplicationVersion != "01.00")
    throw new Exception("Common metadata fields were not interpreted correctly.");

var duplicate = report with { Entries = [StringEntry("CONTENT_ID", "A"), StringEntry("CONTENT_ID", "B")] };
if (duplicate.Metadata.ContentId is not null || duplicate.Metadata.Notes.Count == 0)
    throw new Exception("Duplicate identities must remain ambiguous.");

if (Ps4PkgContentTypes.Describe(0x1A) != "PS4 game data" ||
    Ps4PkgContentTypes.Describe(0x1B) != "PS4 additional content" ||
    Ps4PkgContentTypes.Describe(0x1C) != "PS4 additional license" ||
    Ps4PkgContentTypes.Describe(0x1E) != "PS4 delta patch" ||
    !Ps4PkgContentTypes.Describe(0xFE).Contains("0xFE"))
    throw new Exception("Package content types must preserve unknown values.");

Console.WriteLine("PS4 metadata interpretation checks passed.");
