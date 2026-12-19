using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record Ps4PkgEntryReport(
    uint Id,
    string KnownName,
    uint NameTableOffset,
    uint Flags1,
    uint Flags2,
    uint Offset,
    uint Size,
    bool IsEncrypted);

public sealed record Ps4PkgHeaderReport(
    string SourcePath,
    uint PackageType,
    uint FileCount,
    uint EntryCount,
    ushort ScEntryCount,
    ushort EntryCountMirror,
    ulong EntryTableOffset,
    ulong BodyOffset,
    ulong BodySize,
    ulong ContentOffset,
    ulong ContentSize,
    string ContentId,
    uint DrmType,
    uint ContentType,
    uint ContentFlags,
    uint PfsImageCount,
    ulong PfsImageOffset,
    ulong PfsImageSize,
    ulong DeclaredPackageSize,
    long ActualPackageSize,
    int InvalidEntryRangeCount,
    int EncryptedEntryCount,
    IReadOnlyList<Ps4PkgEntryReport> EntryPreview,
    string Assessment,
    IReadOnlyList<string> Warnings)
{
    public string ContentTypeName => Ps4PkgContentTypes.Describe(ContentType);
}

public static class Ps4PkgContentTypes
{
    // These are public content-type descriptions, not a complete classification
    // of retail, patch, remaster, or add-on package behavior.
    public static string Describe(uint value) => value switch
    {
        0x1A => "PS4 game data",
        0x1B => "PS4 additional content",
        0x1C => "PS4 additional license",
        0x1E => "PS4 delta patch",
        _ => $"Unknown content type (0x{value:X})"
    };
}

/// <summary>
/// Bounded, read-only inspection of public PS4 PKG header and entry-table metadata.
/// It does not decrypt, extract, bypass licensing, or modify package data.
/// </summary>
public sealed class Ps4PkgHeaderInspector
{
    private const int HeaderSize = 0x5A0;
    private const uint PkgMagic = 0x7F434E54;
    private const uint MaximumEntries = 2_000_000;
    private const int MaximumPreviewEntries = 128;
    private const int EntrySize = 0x20;

    private static readonly IReadOnlyDictionary<uint, string> KnownEntryNames =
        new Dictionary<uint, string>
        {
            [0x0001] = "digests",
            [0x0010] = "entry_keys",
            [0x0020] = "image_key",
            [0x0080] = "general_digests",
            [0x0100] = "metas",
            [0x0200] = "entry_names",
            [0x0400] = "license.dat",
            [0x0401] = "license.info",
            [0x0402] = "nptitle.dat",
            [0x0403] = "npbind.dat",
            [0x0404] = "selfinfo.dat",
            [0x0406] = "imageinfo.dat",
            [0x0409] = "psreserved.dat",
            [0x1000] = "param.sfo",
            [0x1001] = "playgo-chunk.dat",
            [0x1002] = "playgo-chunk.sha",
            [0x1003] = "playgo-manifest.xml",
            [0x1004] = "pronunciation.xml",
            [0x1005] = "pronunciation.sig",
            [0x1006] = "pic1.png",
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

    public Ps4PkgHeaderReport Inspect(string pkgPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(pkgPath);
        if (!File.Exists(path)) throw new FileNotFoundException("PS4 PKG file not found.", path);

        FileSystemPathSafety.RejectReparsePoints(path, "PS4 PKG source");
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, FileOptions.RandomAccess);
        long actualLength = stream.Length;
        if (actualLength < HeaderSize)
            throw new InvalidDataException("PS4 PKG is shorter than the documented 0x5A0-byte public header.");

        // Keep one read-only handle for the complete inspection. On Windows the
        // FileShare.Read contract prevents a writer from swapping header/table
        // contents between the two reads.
        byte[] header = new byte[HeaderSize];
        stream.Position = 0;
        stream.ReadExactly(header);

        uint magic = U32(header, 0x00);
        if (magic != PkgMagic)
            throw new InvalidDataException($"Unrecognized PS4 PKG magic 0x{magic:X8}; expected 0x{PkgMagic:X8}.");

        uint packageType = U32(header, 0x04);
        uint fileCount = U32(header, 0x0C);
        uint entryCount = U32(header, 0x10);
        ushort scEntryCount = U16(header, 0x14);
        ushort entryCountMirror = U16(header, 0x16);
        ulong entryTableOffset = U32(header, 0x18);
        ulong bodyOffset = U64(header, 0x20);
        ulong bodySize = U64(header, 0x28);
        ulong contentOffset = U64(header, 0x30);
        ulong contentSize = U64(header, 0x38);
        string contentId = Encoding.ASCII.GetString(header, 0x40, 0x24).TrimEnd('\0', ' ');
        uint drmType = U32(header, 0x70);
        uint contentType = U32(header, 0x74);
        uint contentFlags = U32(header, 0x78);
        uint pfsImageCount = U32(header, 0x404);
        ulong pfsImageOffset = U64(header, 0x410);
        ulong pfsImageSize = U64(header, 0x418);
        ulong declaredPackageSize = U64(header, 0x430);

        var warnings = new List<string>();
        if (entryCount > ushort.MaxValue || entryCountMirror != entryCount)
            warnings.Add($"The secondary 16-bit entry-count field ({entryCountMirror}) does not match the primary entry count ({entryCount}).");
        if (fileCount > MaximumEntries || entryCount > MaximumEntries)
            throw new InvalidDataException("PKG file/entry count exceeds the two-million-entry inspection limit.");

        ulong entryBytes = checked((ulong)entryCount * EntrySize);
        bool entryTableStartsAfterHeader = entryCount == 0 || entryTableOffset >= HeaderSize;
        bool entryTableValid =
            entryTableStartsAfterHeader &&
            entryTableOffset <= (ulong)actualLength &&
            entryBytes <= (ulong)actualLength - Math.Min(entryTableOffset, (ulong)actualLength);
        if (!entryTableStartsAfterHeader)
            warnings.Add("The declared entry table overlaps the fixed 0x5A0-byte PKG header.");
        else if (!entryTableValid)
            warnings.Add("The declared entry table extends beyond the package file.");

        if (bodyOffset > (ulong)actualLength || bodySize > (ulong)actualLength - Math.Min(bodyOffset, (ulong)actualLength))
            warnings.Add("The declared package body range extends beyond the package file.");

        if (contentSize > 0 &&
            (contentOffset > (ulong)actualLength || contentSize > (ulong)actualLength - Math.Min(contentOffset, (ulong)actualLength)))
            warnings.Add("The declared package content range extends beyond the package file.");

        if (pfsImageCount > 0 &&
            (pfsImageOffset > (ulong)actualLength || pfsImageSize > (ulong)actualLength - Math.Min(pfsImageOffset, (ulong)actualLength)))
            warnings.Add("The declared external PFS image range extends beyond the package file.");

        if (declaredPackageSize != 0 && declaredPackageSize != (ulong)actualLength)
            warnings.Add($"Header package size ({declaredPackageSize}) differs from actual file size ({actualLength}).");

        if (string.IsNullOrWhiteSpace(contentId))
            warnings.Add("The package content ID is empty or unavailable in the public header.");

        var preview = new List<Ps4PkgEntryReport>(Math.Min((int)entryCount, MaximumPreviewEntries));
        var validEntryRanges = new List<(ulong Start, ulong End)>(
            Math.Min((int)entryCount, 100_000));
        int invalidEntryRangeCount = 0;
        int encryptedEntryCount = 0;

        if (entryTableValid && entryCount > 0)
        {
            stream.Position = checked((long)entryTableOffset);
            byte[] entry = new byte[EntrySize];
            for (uint index = 0; index < entryCount; index++)
            {
                if ((index & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
                stream.ReadExactly(entry);

                uint id = U32(entry, 0x00);
                uint nameTableOffset = U32(entry, 0x04);
                uint flags1 = U32(entry, 0x08);
                uint flags2 = U32(entry, 0x0C);
                uint dataOffset = U32(entry, 0x10);
                uint dataSize = U32(entry, 0x14);
                bool encrypted = (flags1 & 0x80000000) != 0;

                if (encrypted) encryptedEntryCount++;
                bool outsidePackage = dataOffset > (ulong)actualLength ||
                    dataSize > (ulong)actualLength - Math.Min((ulong)dataOffset, (ulong)actualLength);
                ulong dataEnd = (ulong)dataOffset + dataSize;
                bool overlapsFixedHeader = dataSize > 0 && dataOffset < HeaderSize;
                bool overlapsEntryTable = dataSize > 0 && entryTableValid &&
                    (ulong)dataOffset < entryTableOffset + entryBytes &&
                    entryTableOffset < dataEnd;

                if (outsidePackage || overlapsFixedHeader || overlapsEntryTable)
                    invalidEntryRangeCount++;
                else if (dataSize > 0)
                    validEntryRanges.Add(((ulong)dataOffset, dataEnd));

                if (preview.Count < MaximumPreviewEntries)
                {
                    string name = KnownEntryNames.TryGetValue(id, out string? known)
                        ? known
                        : $"entry-id-0x{id:X4}";
                    preview.Add(new Ps4PkgEntryReport(
                        id, name, nameTableOffset, flags1, flags2, dataOffset, dataSize, encrypted));
                }
            }
        }

        validEntryRanges.Sort(static (left, right) =>
            left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.End.CompareTo(right.End));
        ulong furthestEntryEnd = 0;
        int overlappingEntryRangeCount = 0;
        foreach ((ulong start, ulong end) in validEntryRanges)
        {
            if (start < furthestEntryEnd)
                overlappingEntryRangeCount++;
            if (end > furthestEntryEnd)
                furthestEntryEnd = end;
        }
        if (overlappingEntryRangeCount > 0)
        {
            invalidEntryRangeCount += overlappingEntryRangeCount;
            warnings.Add($"{overlappingEntryRangeCount:N0} PKG entry payload range(s) overlap another entry payload.");
        }

        if (invalidEntryRangeCount > 0)
            warnings.Add($"{invalidEntryRangeCount:N0} PKG entry data range(s) are outside the package or overlap fixed header/entry-table metadata or another payload.");

        cancellationToken.ThrowIfCancellationRequested();
        string assessment = pfsImageCount > 0
            ? "Recognized PS4 PKG header and bounded entry-table metadata. The PFS payload may be encrypted; this report does not unlock or extract it."
            : "Recognized PS4 PKG header and bounded entry-table metadata. No external PFS image is declared in the inspected header fields.";

        return new Ps4PkgHeaderReport(
            path, packageType, fileCount, entryCount, scEntryCount, entryCountMirror,
            entryTableOffset, bodyOffset, bodySize, contentOffset, contentSize,
            contentId, drmType, contentType, contentFlags, pfsImageCount, pfsImageOffset,
            pfsImageSize, declaredPackageSize, actualLength, invalidEntryRangeCount,
            encryptedEntryCount, preview.AsReadOnly(), assessment, warnings.AsReadOnly());
    }

    /// <summary>
    /// Reads the complete bounded PKG entry table for extraction planning.
    /// This does not decrypt entries or open the PFS image.
    /// </summary>
    public IReadOnlyList<Ps4PkgEntryReport> ReadEntries(
        string pkgPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(pkgPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("PS4 PKG file not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PS4 PKG source");

        // Acquire the read-only handle before inspecting the header. Keeping this
        // handle open across both reads prevents a same-length table/payload rewrite
        // between validation and enumeration on platforms honoring FileShare.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, FileOptions.RandomAccess);
        long lockedLength = stream.Length;
        Ps4PkgHeaderReport report = Inspect(path, cancellationToken);
        if (stream.Length != lockedLength || report.ActualPackageSize != lockedLength)
            throw new InvalidDataException("PKG file length changed during stable entry-table inspection.");
        if (report.EntryCount > 100_000)
            throw new InvalidDataException("PKG entry count exceeds the 100,000-entry extraction-planning limit.");
        if (report.InvalidEntryRangeCount > 0)
            throw new InvalidDataException("PKG contains invalid or overlapping entry payload ranges; no entries were enumerated.");
        if (report.Warnings.Any(warning =>
                warning.Contains("entry table overlaps", StringComparison.OrdinalIgnoreCase) ||
                warning.Contains("entry table extends", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("PKG entry table range is invalid; no entries were enumerated.");
        if (report.EntryCount > 0 &&
            report.EntryPreview.Count != Math.Min((int)report.EntryCount, MaximumPreviewEntries))
            throw new InvalidDataException("PKG entry table could not be fully validated; no entries were enumerated.");

        var entries = new List<Ps4PkgEntryReport>(checked((int)report.EntryCount));
        if (report.EntryCount == 0)
            return entries.AsReadOnly();

        ulong tableBytes = checked((ulong)report.EntryCount * EntrySize);
        if (report.EntryTableOffset > (ulong)stream.Length ||
            tableBytes > (ulong)stream.Length - report.EntryTableOffset)
            throw new InvalidDataException("PKG entry table changed or extends beyond the package file.");
        stream.Position = checked((long)report.EntryTableOffset);
        byte[] record = new byte[EntrySize];

        for (uint index = 0; index < report.EntryCount; index++)
        {
            if ((index & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(record);

            uint id = U32(record, 0x00);
            uint nameTableOffset = U32(record, 0x04);
            uint flags1 = U32(record, 0x08);
            uint flags2 = U32(record, 0x0C);
            uint dataOffset = U32(record, 0x10);
            uint dataSize = U32(record, 0x14);
            ulong dataEnd = (ulong)dataOffset + dataSize;
            bool outsidePackage = (ulong)dataOffset > (ulong)stream.Length ||
                (ulong)dataSize > (ulong)stream.Length - Math.Min((ulong)dataOffset, (ulong)stream.Length);
            bool overlapsHeader = dataSize > 0 && dataOffset < HeaderSize;
            bool overlapsTable = dataSize > 0 &&
                (ulong)dataOffset < report.EntryTableOffset + tableBytes &&
                report.EntryTableOffset < dataEnd;
            if (outsidePackage || overlapsHeader || overlapsTable)
                throw new InvalidDataException($"PKG entry 0x{id:X4} has an invalid or overlapping payload range.");
            string name = KnownEntryNames.TryGetValue(id, out string? known)
                ? known
                : $"entry-id-0x{id:X4}";
            entries.Add(new Ps4PkgEntryReport(
                id, name, nameTableOffset, flags1, flags2, dataOffset, dataSize,
                (flags1 & 0x80000000) != 0));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return entries.AsReadOnly();
    }

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, sizeof(ushort)));

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, sizeof(uint)));

    private static ulong U64(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, sizeof(ulong)));
}
