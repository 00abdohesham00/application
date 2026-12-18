using System.Buffers.Binary;
using System.Text;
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


static byte[] BuildSfoFixture()
{
    var entries = new (string Key, ushort Format, byte[] Value)[]
    {
        ("TITLE", 0x0204, Encoding.UTF8.GetBytes("Example\\0")),
        ("TITLE_01", 0x0204, Encoding.UTF8.GetBytes("Localized\\0")),
        ("CONTENT_ID", 0x0204, Encoding.UTF8.GetBytes("CONTENT-A\\0")),
        ("APP_TYPE", 0x0404, new byte[] { 3, 0, 0, 0 })
    };
    byte[] keys = entries.SelectMany(entry => Encoding.UTF8.GetBytes(entry.Key + "\\0")).ToArray();
    int keyTableOffset = 20 + entries.Length * 16;
    int dataTableOffset = keyTableOffset + keys.Length;
    int dataLength = entries.Sum(entry => entry.Value.Length);
    byte[] bytes = new byte[dataTableOffset + dataLength];
    bytes[0] = 0;
    bytes[1] = (byte)'P';
    bytes[2] = (byte)'S';
    bytes[3] = (byte)'F';
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0x101);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)keyTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)dataTableOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)entries.Length);
    int keyOffset = 0;
    int dataOffset = 0;
    for (int index = 0; index < entries.Length; index++)
    {
        int record = 20 + index * 16;
        var entry = entries[index];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(record), (ushort)keyOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(record + 2), entry.Format);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 4), (uint)entry.Value.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 8), (uint)entry.Value.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(record + 12), (uint)dataOffset);
        keyOffset += Encoding.UTF8.GetByteCount(entry.Key) + 1;
        entry.Value.CopyTo(bytes, dataTableOffset + dataOffset);
        dataOffset += entry.Value.Length;
    }
    keys.CopyTo(bytes, keyTableOffset);
    return bytes;
}

static byte[] BuildPkgFixture(uint contentType)
{
    byte[] bytes = new byte[0x5A0];
    bytes[0] = 0x7F;
    bytes[1] = (byte)'C';
    bytes[2] = (byte)'N';
    bytes[3] = (byte)'T';
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x74), contentType);
    Encoding.ASCII.GetBytes("UP0000-CUSA00001_00-EXAMPLE000000001").CopyTo(bytes, 0x40);
    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(0x430), (ulong)bytes.Length);
    return bytes;
}

string tempRoot = Path.Combine(Path.GetTempPath(), "Ps4Metadata.Tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
try
{
    string sfoPath = Path.Combine(tempRoot, "param.sfo");
    File.WriteAllBytes(sfoPath, BuildSfoFixture());
    Ps4SfoReport parsedSfo = new Ps4SfoInspector().Inspect(sfoPath);
    if (parsedSfo.Metadata.Title != "Example" ||
        parsedSfo.Metadata.LocalizedTitles["TITLE_01"] != "Localized" ||
        parsedSfo.Metadata.ApplicationTypeName != "Demo app" ||
        parsedSfo.Metadata.ContentId != "CONTENT-A")
        throw new Exception("Binary PARAM.SFO parser did not return expected metadata.");

    string pkgPath = Path.Combine(tempRoot, "sample.pkg");
    File.WriteAllBytes(pkgPath, BuildPkgFixture(0x1E));
    Ps4PkgHeaderReport parsedPkg = new Ps4PkgHeaderInspector().Inspect(pkgPath);
    if (parsedPkg.ContentTypeName != "PS4 delta patch" ||
        parsedPkg.DeclaredPackageSize != (ulong)new FileInfo(pkgPath).Length ||
        parsedPkg.InvalidEntryRangeCount != 0)
        throw new Exception("Binary PKG header parser did not return expected content metadata.");
}
finally
{
    Directory.Delete(tempRoot, recursive: true);
}

Console.WriteLine("PS4 metadata interpretation and binary parser checks passed.");
