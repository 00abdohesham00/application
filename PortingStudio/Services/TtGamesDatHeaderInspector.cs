using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record TtGamesDatPhysicalRecord(
    uint Index,
    ulong PayloadOffset,
    uint StoredSize,
    uint UnpackedSize,
    bool IsCompressed,
    bool IsWithinDatBounds);

public sealed record TtGamesDatHeaderReport(
    string SourcePath,
    string Format,
    bool IsSeparateHeader,
    int FormatVersion,
    long HeaderOffset,
    long HeaderLength,
    uint FileCount,
    uint NameCount,
    uint NameTableBytes,
    string Assessment,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<TtGamesDatPhysicalRecord>? PhysicalRecords = null,
    uint PhysicalRecordsOmitted = 0);

/// <summary>
/// Bounded, read-only structural inspection of documented TT Games DAT/HDR
/// metadata. It does not extract, decrypt, decompress, or claim title/platform
/// compatibility. CC4 layout observations are community-format research and
/// must still be validated against authorized samples from each game build.
/// </summary>
public sealed class TtGamesDatHeaderInspector
{
    private const long MaximumHeaderBytes = 64L * 1024 * 1024;
    private const uint MaximumEntries = 2_000_000;
    private const int MaximumExposedPhysicalRecords = 100_000;

    public TtGamesDatHeaderReport Inspect(
        string datPath,
        string? hdrPath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datPath);
        cancellationToken.ThrowIfCancellationRequested();
        string dat = Path.GetFullPath(datPath);
        if (!File.Exists(dat)) throw new FileNotFoundException("DAT file not found.", dat);
        RejectReparse(dat);
        using var datStream = new FileStream(
            dat, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, FileOptions.RandomAccess);
        long datLength = datStream.Length;

        string? hdr = string.IsNullOrWhiteSpace(hdrPath) ? null : Path.GetFullPath(hdrPath);
        if (hdr is null)
        {
            string companion = Path.ChangeExtension(dat, ".hdr");
            if (File.Exists(companion)) hdr = companion;
        }
        if (hdr is not null)
        {
            if (!File.Exists(hdr)) throw new FileNotFoundException("HDR companion not found.", hdr);
            RejectReparse(hdr);
        }

        string source = hdr ?? dat;
        byte[] bytes;
        long baseOffset;
        long metadataEnd;
        long reportOffset;
        var warnings = new List<string>();

        if (hdr is not null)
        {
            using var hdrStream = new FileStream(
                hdr, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 128 * 1024, FileOptions.SequentialScan);
            long hdrLength = hdrStream.Length;
            if (hdrLength > MaximumHeaderBytes)
                throw new InvalidDataException("DAT/HDR metadata source exceeds the 64 MiB inspection limit.");
            if (hdrLength < 12)
                throw new InvalidDataException("HDR companion is shorter than its prefix and common header.");

            // Allocate only from the opened, read-locked handle's bounded length.
            bytes = new byte[checked((int)hdrLength)];
            hdrStream.ReadExactly(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            baseOffset = 4; // documented HDR prefix/DUMMY word
            metadataEnd = bytes.Length;
            reportOffset = baseOffset;
        }
        else
        {
            // DAT payloads can be many gigabytes. Read only the small prefix and
            // the declared metadata region instead of loading the entire DAT.
            if (datLength < 8)
                throw new InvalidDataException("DAT metadata source is too short.");

            Span<byte> prefix = stackalloc byte[16];
            int prefixLength = (int)Math.Min(prefix.Length, datLength);
            datStream.Position = 0;
            datStream.ReadExactly(prefix[..prefixLength]);
            cancellationToken.ThrowIfCancellationRequested();
            if (prefixLength == prefix.Length && prefix.SequenceEqual("CMP2CMP2CMP2CMP2"u8))
                return Unknown(source, false, 0, "Whole-DAT CMP2 compression is present; decompression is not performed by this inspector.");

            string prefixSignature = Encoding.ASCII.GetString(prefix[..4]);
            if (prefixSignature is "DFLT" or "RFPK" or "LZ2K" or "ZIPX" or "OODL")
                return Unknown(source, false, 0,
                    $"Candidate TT Games wrapper signature '{prefixSignature}' is reported in public format research, but its use in this title/build is unverified; no decompression is attempted.");

            uint rawOffset = U32LE(prefix, 0);
            uint infoSize = U32LE(prefix, 4);
            ulong decodedOffset = (rawOffset & 0x80000000) != 0
                ? ((ulong)(rawOffset ^ 0xffffffffu) << 8) + 0x100UL
                : rawOffset;
            if (decodedOffset > (ulong)datLength || infoSize > (ulong)datLength - decodedOffset)
                return Unknown(source, false, decodedOffset <= long.MaxValue ? (long)decodedOffset : 0,
                    "Embedded metadata pointer/size is outside the DAT bounds.");
            if (infoSize > MaximumHeaderBytes)
                throw new InvalidDataException("Embedded DAT metadata exceeds the 64 MiB inspection limit.");
            if (infoSize < 8)
                return Unknown(source, false, (long)decodedOffset, "Embedded metadata block is too short for a common header.");

            bytes = new byte[checked((int)infoSize)];
            datStream.Position = checked((long)decodedOffset);
            datStream.ReadExactly(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            baseOffset = 0;
            metadataEnd = bytes.Length;
            reportOffset = checked((long)decodedOffset);
        }

        if (baseOffset < 0 || baseOffset > bytes.Length - 8)
            return Unknown(source, hdr is not null, reportOffset, "Metadata header offset is outside the file bounds.");

        // CC4 signatures are byte sequences, independent of integer interpretation.
        if (baseOffset <= bytes.Length - 12 &&
            bytes.AsSpan((int)baseOffset + 4, 4).SequenceEqual(".CC4"u8) &&
            bytes.AsSpan((int)baseOffset + 8, 4).SequenceEqual("0TAD"u8))
        {
            return InspectCc4(source, bytes, baseOffset, metadataEnd, hdr is not null,
                datLength, warnings, reportOffset, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return InspectLegacy(source, bytes, baseOffset, metadataEnd, hdr is not null, reportOffset);
    }

    private static TtGamesDatHeaderReport InspectCc4(
        string source, byte[] data, long start, long metadataEnd, bool separate,
        long datLength, List<string> warnings, long reportOffset,
        CancellationToken cancellationToken)
    {
        long remaining = metadataEnd - start;
        if (remaining < 32) throw new InvalidDataException("CC4 header prefix is truncated.");
        int offset = checked((int)start);
        uint headerSize = U32BE(data, offset);
        uint version = U32BE(data, offset + 16);
        uint files = U32BE(data, offset + 20);
        uint names = U32BE(data, offset + 24);
        uint namesSize = U32BE(data, offset + 28);

        if (version is 0 or > 32) throw new InvalidDataException("CC4 format version is outside the supported inspection range.");
        if (files > MaximumEntries || names > MaximumEntries)
            throw new InvalidDataException("CC4 file/name count exceeds the two-million-entry inspection limit.");

        ulong namesStart = (ulong)start + 32;
        ulong entriesStart = checked(namesStart + namesSize);
        ulong entryBytes = checked((ulong)names * (version >= 2 ? 12UL : 10UL));
        ulong tableStart = checked(entriesStart + 4UL + entryBytes);
        if (tableStart > (ulong)metadataEnd || (ulong)metadataEnd - tableStart < 8)
            throw new InvalidDataException("CC4 name block/table header extends beyond the metadata source.");

        uint tableType = U32BE(data, checked((int)tableStart));
        uint tableFiles = U32BE(data, checked((int)tableStart + 4));
        if (tableFiles > MaximumEntries)
            throw new InvalidDataException("CC4 physical file table count exceeds the inspection limit.");
        if (tableFiles != files)
            warnings.Add($"CC4 declared file count ({files}) differs from physical table count ({tableFiles}).");

        // Record width follows the public QuickBMS TYPE_BOH branches:
        // <= -13: 16 bytes; -12/-11: 16 bytes; -10: 12 bytes; newer: 16 bytes.
        int recordType = unchecked((int)tableType);
        int physicalRecordSize = recordType <= -11 ? 16 :
            recordType <= -10 ? 12 : 16;
        ulong tableBytes = checked((ulong)tableFiles * (uint)physicalRecordSize);
        if (tableBytes > (ulong)metadataEnd - tableStart - 8)
            throw new InvalidDataException("CC4 physical file table is truncated or exceeds the metadata source.");

        int recordOffset = checked((int)tableStart + 8);
        uint inspectedRecords = 0;
        uint compressedRecords = 0;
        uint outOfBoundsRecords = 0;
        uint physicalRecordsOmitted = 0;
        var physicalRecords = new List<TtGamesDatPhysicalRecord>(Math.Min((int)tableFiles, MaximumExposedPhysicalRecords));
        var validPayloadRanges = new List<(ulong Start, ulong End)>();
        for (uint i = 0; i < tableFiles; i++)
        {
            if ((i & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int entry = checked(recordOffset + checked((int)(i * (uint)physicalRecordSize)));
            ulong payloadOffset;
            uint compressedSize;
            uint unpackedSize;
            bool isCompressed;
            int type = unchecked((int)tableType);
            if (type <= -13)
            {
                ushort packedFlag = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(entry, 2));
                payloadOffset = U32BE(data, entry + 4);
                compressedSize = U32BE(data, entry + 8);
                unpackedSize = U32BE(data, entry + 12);
                isCompressed = packedFlag != 0 || compressedSize != unpackedSize;
            }
            else if (type <= -11)
            {
                // -12/-11 records store a full 64-bit byte offset followed by
                // compressed size and a size field whose high bit marks packing.
                payloadOffset = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(entry, 8));
                compressedSize = U32BE(data, entry + 8);
                uint packedSize = U32BE(data, entry + 12);
                unpackedSize = packedSize & 0x7fffffff;
                isCompressed = (packedSize & 0x80000000) != 0 || compressedSize != unpackedSize;
            }
            else if (type <= -10)
            {
                payloadOffset = U32BE(data, entry);
                compressedSize = U32BE(data, entry + 4);
                uint packedSize = U32BE(data, entry + 8);
                unpackedSize = packedSize & 0x7fffffff;
                isCompressed = (packedSize & 0x80000000) != 0 || compressedSize != unpackedSize;
            }
            else
            {
                uint highOffset = U32BE(data, entry);
                compressedSize = U32BE(data, entry + 4);
                unpackedSize = U32BE(data, entry + 8);
                byte packedFlag = data[entry + 12];
                byte lowOffset = data[entry + 15];
                payloadOffset = ((ulong)highOffset << 8) | lowOffset;
                isCompressed = packedFlag != 0 || compressedSize != unpackedSize;
            }

            if (isCompressed) compressedRecords++;
            bool isWithinDatBounds = payloadOffset <= (ulong)datLength &&
                compressedSize <= (ulong)datLength - payloadOffset;
            if (!isWithinDatBounds)
            {
                outOfBoundsRecords++;
            }
            else if (compressedSize > 0)
            {
                // Keep only bounded, in-file ranges. This is metadata validation;
                // no payload bytes are read. Exact aliases are tracked separately
                // from partial overlaps because some archives may intentionally
                // reference one stored blob from multiple logical resources.
                validPayloadRanges.Add((payloadOffset, checked(payloadOffset + compressedSize)));
            }
            if (physicalRecords.Count < MaximumExposedPhysicalRecords)
                physicalRecords.Add(new TtGamesDatPhysicalRecord(
                    i, payloadOffset, compressedSize, unpackedSize, isCompressed, isWithinDatBounds));
            else
                physicalRecordsOmitted++;
            inspectedRecords++;
        }

        uint overlappingRecords = 0;
        uint exactAliasRecords = 0;
        uint partialOverlapRecords = 0;
        cancellationToken.ThrowIfCancellationRequested();
        validPayloadRanges.Sort(static (left, right) =>
        {
            int byStart = left.Start.CompareTo(right.Start);
            return byStart != 0 ? byStart : left.End.CompareTo(right.End);
        });
        cancellationToken.ThrowIfCancellationRequested();

        ulong furthestEnd = 0;
        (ulong Start, ulong End) previousRange = default;
        bool hasPreviousRange = false;
        int rangeIndex = 0;
        foreach (var range in validPayloadRanges)
        {
            if ((rangeIndex++ & 0x3FF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            bool exactAlias = hasPreviousRange &&
                range.Start == previousRange.Start && range.End == previousRange.End;
            if (hasPreviousRange && range.Start < furthestEnd)
            {
                overlappingRecords++;
                if (exactAlias)
                    exactAliasRecords++;
                else
                    partialOverlapRecords++;
            }

            if (!hasPreviousRange || range.End > furthestEnd)
                furthestEnd = range.End;
            previousRange = range;
            hasPreviousRange = true;
        }

        if (outOfBoundsRecords > 0)
            warnings.Add($"{outOfBoundsRecords:N0} of {inspectedRecords:N0} physical records point outside the DAT file bounds.");
        if (overlappingRecords > 0)
            warnings.Add($"{overlappingRecords:N0} valid payload ranges overlap another record ({exactAliasRecords:N0} exact aliases, {partialOverlapRecords:N0} partial overlaps). Shared/overlapping storage may be intentional for this title; inspect before extraction.");
        string assessment = $"CC4/0TAD metadata recognized (version {version}); {files:N0} logical files, {names:N0} name entries, {namesSize:N0} name bytes. {inspectedRecords:N0} physical records inspected; {compressedRecords:N0} appear compressed by size/flags; {outOfBoundsRecords:N0} payload ranges are outside the DAT bounds; {overlappingRecords:N0} valid ranges overlap ({exactAliasRecords:N0} exact aliases, {partialOverlapRecords:N0} partial overlaps). No payloads were read or decompressed.";
        if (headerSize != 0 && headerSize > remaining)
            warnings.Add("CC4 header-size field exceeds the available metadata source; field semantics may vary by title.");
        return new TtGamesDatHeaderReport(source, "CC4/0TAD", separate, (int)version, reportOffset, remaining,
            files, names, namesSize, assessment, warnings,
            physicalRecords.AsReadOnly(), physicalRecordsOmitted);
    }

    private static TtGamesDatHeaderReport InspectLegacy(string source, byte[] data, long start, long metadataEnd, bool separate, long reportOffset)
    {
        int offset = checked((int)start);
        uint rawType = U32LE(data, offset);
        int type = unchecked((int)rawType);
        uint files = U32LE(data, offset + 4);
        if (files > MaximumEntries)
            throw new InvalidDataException("Legacy DAT file count exceeds the two-million-entry inspection limit.");
        ulong tableStart = (ulong)start + 8;
        ulong tableBytes = checked((ulong)files * 16UL);
        if (tableStart > (ulong)metadataEnd || tableBytes > (ulong)metadataEnd - tableStart)
            throw new InvalidDataException("Legacy DAT file table is truncated or exceeds the metadata source.");

        ulong nameInfo = tableStart + tableBytes;
        if (nameInfo + 4 > (ulong)metadataEnd)
            return new TtGamesDatHeaderReport(source, "Legacy DAT", separate, 0, reportOffset, metadataEnd - start,
                files, 0, 0, $"Legacy 16-byte file table bounds verified ({files:N0} entries); name table is absent or outside this metadata source.",
                new[] { "Legacy table field variants are title/version dependent; file names and payloads are not parsed." });

        uint names = U32LE(data, checked((int)nameInfo));
        if (names > MaximumEntries)
            throw new InvalidDataException("Legacy DAT name count exceeds the two-million-entry inspection limit.");
        int nameRecordSize = type <= -5 ? 12 : 8;
        ulong namesStart = nameInfo + 4;
        ulong namesBytes = checked((ulong)names * (uint)nameRecordSize);
        if (namesBytes > (ulong)metadataEnd - namesStart)
            throw new InvalidDataException("Legacy DAT name table is truncated or exceeds the metadata source.");

        return new TtGamesDatHeaderReport(source, "Legacy DAT", separate, 0, reportOffset, metadataEnd - start,
            files, names, 0,
            $"Legacy metadata recognized; {files:N0} 16-byte file records and {names:N0} name records fit within the source bounds. Names/payloads are not decoded.",
            Array.Empty<string>());
    }

    private static TtGamesDatHeaderReport Unknown(string source, bool separate, long offset, string reason) =>
        new(source, "Unknown/unverified", separate, 0, offset, 0, 0, 0, 0,
            "No supported structure was established. " + reason, new[] { reason });

    private static void RejectReparse(string path) =>
        FileSystemPathSafety.RejectReparsePoints(path, "DAT/HDR metadata source");

    private static uint U32LE(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    private static uint U32BE(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
}

