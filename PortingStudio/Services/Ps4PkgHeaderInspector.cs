using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record Ps4PkgHeaderReport(
    string SourcePath,
    uint PackageType,
    uint FileCount,
    uint EntryCount,
    ulong EntryTableOffset,
    ulong BodyOffset,
    ulong BodySize,
    string ContentId,
    uint DrmType,
    uint ContentType,
    uint ContentFlags,
    uint PfsImageCount,
    ulong PfsImageOffset,
    ulong PfsImageSize,
    ulong DeclaredPackageSize,
    long ActualPackageSize,
    string Assessment,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Bounded, read-only inspection of the public PS4 PKG header.
/// It does not decrypt, extract, bypass licensing, or modify package data.
/// </summary>
public sealed class Ps4PkgHeaderInspector
{
    private const int HeaderSize = 0x5A0;
    private const uint PkgMagic = 0x7F434E54;
    private const uint MaximumEntries = 2_000_000;

    public Ps4PkgHeaderReport Inspect(string pkgPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        string path = Path.GetFullPath(pkgPath);
        if (!File.Exists(path)) throw new FileNotFoundException("PS4 PKG file not found.", path);

        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Refusing to inspect a symbolic link or reparse-point package.");
        if (info.Length < HeaderSize)
            throw new InvalidDataException("PS4 PKG is shorter than the documented 0x5A0-byte public header.");

        byte[] header = new byte[HeaderSize];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            stream.ReadExactly(header);

        uint magic = U32(header, 0x00);
        if (magic != PkgMagic)
            throw new InvalidDataException($"Unrecognized PS4 PKG magic 0x{magic:X8}; expected 0x{PkgMagic:X8}.");

        uint packageType = U32(header, 0x04);
        uint fileCount = U32(header, 0x0C);
        uint entryCount = U32(header, 0x10);
        ulong entryTableOffset = U32(header, 0x18);
        ulong bodyOffset = U64(header, 0x20);
        ulong bodySize = U64(header, 0x28);
        string contentId = Encoding.ASCII.GetString(header, 0x40, 0x24).TrimEnd('\0', ' ');
        uint drmType = U32(header, 0x70);
        uint contentType = U32(header, 0x74);
        uint contentFlags = U32(header, 0x78);
        uint pfsImageCount = U32(header, 0x404);
        ulong pfsImageOffset = U64(header, 0x410);
        ulong pfsImageSize = U64(header, 0x418);
        ulong declaredPackageSize = U64(header, 0x430);

        var warnings = new List<string>();
        if (fileCount > MaximumEntries || entryCount > MaximumEntries)
            throw new InvalidDataException("PKG file/entry count exceeds the two-million-entry inspection limit.");

        const ulong entrySize = 0x20;
        ulong entryBytes = checked((ulong)entryCount * entrySize);
        if (entryTableOffset > (ulong)info.Length || entryBytes > (ulong)info.Length - entryTableOffset)
            warnings.Add("The declared entry table extends beyond the package file.");

        if (bodyOffset > (ulong)info.Length || bodySize > (ulong)info.Length - Math.Min(bodyOffset, (ulong)info.Length))
            warnings.Add("The declared package body range extends beyond the package file.");

        if (pfsImageCount > 0 &&
            (pfsImageOffset > (ulong)info.Length || pfsImageSize > (ulong)info.Length - Math.Min(pfsImageOffset, (ulong)info.Length)))
            warnings.Add("The declared external PFS image range extends beyond the package file.");

        if (declaredPackageSize != 0 && declaredPackageSize != (ulong)info.Length)
            warnings.Add($"Header package size ({declaredPackageSize}) differs from actual file size ({info.Length}).");

        if (string.IsNullOrWhiteSpace(contentId))
            warnings.Add("The package content ID is empty or unavailable in the public header.");

        string assessment = pfsImageCount > 0
            ? "Recognized PS4 PKG header with a declared PFS image. The PFS payload may be encrypted; this report does not unlock or extract it."
            : "Recognized PS4 PKG header. No external PFS image is declared in the inspected header fields.";

        return new Ps4PkgHeaderReport(
            path, packageType, fileCount, entryCount, entryTableOffset, bodyOffset, bodySize,
            contentId, drmType, contentType, contentFlags, pfsImageCount, pfsImageOffset,
            pfsImageSize, declaredPackageSize, info.Length, assessment, warnings.AsReadOnly());
    }

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, sizeof(uint)));

    private static ulong U64(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, sizeof(ulong)));
}
