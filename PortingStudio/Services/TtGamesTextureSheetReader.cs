using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record TtGamesTextureSheetEntry(
    int Index,
    float MinU,
    float MinV,
    float MaxU,
    float MaxV,
    uint MinX,
    uint MinY,
    uint Width,
    uint Height,
    string CompressionFourCc,
    int TrimTop,
    int TrimBottom,
    int TrimRight,
    int TrimLeft,
    uint NameHash);

public sealed record TtGamesTextureSheetDocument(
    int Version,
    bool HasVectorTag,
    int AtlasWidth,
    int AtlasHeight,
    long TextureTableOffset,
    byte[] AtlasDdsBytes,
    IReadOnlyList<TtGamesTextureSheetEntry> Entries,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reads the community-documented TT Games NuTextureSheet v4/v5 table and its
/// trailing DDS atlas. The surrounding CC4 resource header is signature-checked
/// but not fully decoded. This is an extraction reader, not a TSH repacker.
/// </summary>
public sealed class TtGamesTextureSheetReader
{
    public const long MaximumFileBytes = 512L * 1024 * 1024;
    public const int MaximumEntries = 65_536;
    private const int EntryBytes = 56;
    private const int MaximumHeaderSearchBytes = 16 * 1024 * 1024;

    public TtGamesTextureSheetDocument Read(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        FileSystemPathSafety.RejectReparsePoints(path, "TT Games TSH source");
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("TSH source must be between 1 byte and 512 MiB.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        int bytesRead = 0;
        while (bytesRead < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int requested = Math.Min(128 * 1024, bytes.Length - bytesRead);
            int read = stream.Read(bytes, bytesRead, requested);
            if (read == 0)
                throw new EndOfStreamException("TSH source ended before its declared file length was read.");
            bytesRead = checked(bytesRead + read);
        }
        if (stream.Length != bytes.LongLength)
            throw new IOException("TSH source length changed while it was being read.");
        cancellationToken.ThrowIfCancellationRequested();
        return Read(bytes, cancellationToken);
    }

    public TtGamesTextureSheetDocument Read(
        ReadOnlySpan<byte> fileBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fileBytes.Length < 8 + 8 + 8 + 20 + 128 ||
            fileBytes.Length > MaximumFileBytes)
            throw new InvalidDataException("TSH source is shorter than the minimum supported structure or exceeds 512 MiB.");

        if (!fileBytes.Slice(4, 4).SequenceEqual(".CC4"u8))
            throw new InvalidDataException("TSH outer NuFileHeader does not contain the expected .CC4 signature.");

        int tableOffset = FindTextureSheetTable(fileBytes, cancellationToken);
        int headerOffset = checked(tableOffset - 8);
        uint blockSize = BinaryPrimitives.ReadUInt32BigEndian(fileBytes.Slice(headerOffset, 4));
        if (blockSize == 0 || blockSize > MaximumFileBytes)
            throw new InvalidDataException("TSH texture-sheet block declares an invalid size.");

        int version = checked((int)BinaryPrimitives.ReadUInt32BigEndian(fileBytes.Slice(tableOffset + 8, 4)));
        ReadOnlySpan<byte> vectorTag = fileBytes.Slice(tableOffset + 12, 4);
        bool hasVectorTag = vectorTag.SequenceEqual("ROTV"u8);
        bool zeroVectorTag = vectorTag.SequenceEqual(stackalloc byte[4]);
        if (version == 4 && !hasVectorTag)
            throw new InvalidDataException("TSH version 4 requires the ROTV vector tag.");
        if (version == 5 && !hasVectorTag && !zeroVectorTag)
            throw new InvalidDataException("TSH version 5 vector-tag field must be ROTV or zero.");
        if (version is not 4 and not 5)
            throw new NotSupportedException($"TSH version {version} is not supported; only versions 4 and 5 are implemented.");

        uint declaredCount = BinaryPrimitives.ReadUInt32BigEndian(fileBytes.Slice(tableOffset + 16, 4));
        if (declaredCount is 0 or > MaximumEntries)
            throw new InvalidDataException($"TSH entry count must be between 1 and {MaximumEntries:N0}.");

        long entriesBytes = checked((long)declaredCount * EntryBytes);
        long entriesStart = checked((long)tableOffset + 20);
        long atlasOffsetLong = checked(entriesStart + entriesBytes);
        if (atlasOffsetLong > fileBytes.Length - 128)
            throw new InvalidDataException("TSH entry table is truncated or leaves no complete DDS atlas.");
        int atlasOffset = checked((int)atlasOffsetLong);

        if (!fileBytes.Slice(atlasOffset, 4).SequenceEqual("DDS "u8))
            throw new InvalidDataException("TSH entry table is not followed by an embedded DDS atlas.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(atlasOffset + 4, 4)) != 124)
            throw new InvalidDataException("Embedded TSH DDS header size must be 124 bytes.");
        uint atlasHeightRaw = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(atlasOffset + 12, 4));
        uint atlasWidthRaw = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(atlasOffset + 16, 4));
        if (atlasWidthRaw is 0 or > 32768 || atlasHeightRaw is 0 or > 32768 ||
            (long)atlasWidthRaw * atlasHeightRaw > 64L * 1024 * 1024)
            throw new InvalidDataException("Embedded DDS atlas dimensions are invalid or exceed the 64-million-pixel limit.");
        int atlasWidth = checked((int)atlasWidthRaw);
        int atlasHeight = checked((int)atlasHeightRaw);

        var entries = new List<TtGamesTextureSheetEntry>(checked((int)declaredCount));
        int cursor = checked(tableOffset + 20);
        for (int index = 0; index < declaredCount; index++)
        {
            if ((index & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> data = fileBytes.Slice(cursor, EntryBytes);
            float minU = ReadSingleBigEndian(data, 0);
            float minV = ReadSingleBigEndian(data, 4);
            float maxU = ReadSingleBigEndian(data, 8);
            float maxV = ReadSingleBigEndian(data, 12);
            uint minX = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
            uint minY = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
            uint width = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(24, 4));
            uint height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(28, 4));
            ReadOnlySpan<byte> fourCcBytes = data.Slice(32, 4);
            for (int charIndex = 0; charIndex < fourCcBytes.Length; charIndex++)
            {
                if (fourCcBytes[charIndex] < 0x20 || fourCcBytes[charIndex] > 0x7E)
                    throw new InvalidDataException($"TSH entry {index} contains a non-printable compression FourCC.");
            }
            string fourCc = Encoding.ASCII.GetString(fourCcBytes);
            int trimTop = BinaryPrimitives.ReadInt32BigEndian(data.Slice(36, 4));
            int trimBottom = BinaryPrimitives.ReadInt32BigEndian(data.Slice(40, 4));
            int trimRight = BinaryPrimitives.ReadInt32BigEndian(data.Slice(44, 4));
            int trimLeft = BinaryPrimitives.ReadInt32BigEndian(data.Slice(48, 4));
            uint nameHash = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(52, 4));

            if (!float.IsFinite(minU) || !float.IsFinite(minV) ||
                !float.IsFinite(maxU) || !float.IsFinite(maxV) ||
                minU < 0 || minV < 0 || maxU > 1 || maxV > 1 ||
                minU > maxU || minV > maxV)
                throw new InvalidDataException($"TSH entry {index} has invalid normalized UV bounds.");
            if (width is 0 or > 32768 || height is 0 or > 32768 ||
                minX > atlasWidth || minY > atlasHeight ||
                (ulong)minX + width > (uint)atlasWidth ||
                (ulong)minY + height > (uint)atlasHeight)
                throw new InvalidDataException($"TSH entry {index} crop rectangle lies outside the embedded DDS atlas.");

            entries.Add(new(
                index, minU, minV, maxU, maxV,
                minX, minY, width, height, fourCc,
                trimTop, trimBottom, trimRight, trimLeft, nameHash));
            cursor += EntryBytes;
        }

        cancellationToken.ThrowIfCancellationRequested();
        byte[] atlas = fileBytes[atlasOffset..].ToArray();
        var warnings = new List<string>
        {
            "The surrounding NuResourceHeader is signature-checked but not fully decoded.",
            "The embedded DDS atlas is extracted intact; individual atlas crops are not decoded or recompressed.",
            "TSH repacking and game-runtime compatibility are not implemented."
        };
        if (!hasVectorTag)
            warnings.Add("Version 5 omitted the ROTV vector tag as permitted by the documented variant.");

        return new(
            version, hasVectorTag, atlasWidth, atlasHeight,
            tableOffset, atlas, entries.AsReadOnly(), warnings.AsReadOnly());
    }

    private static int FindTextureSheetTable(
        ReadOnlySpan<byte> bytes,
        CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> marker = "HSXT"u8;
        int searchEnd = Math.Min(bytes.Length - 20, MaximumHeaderSearchBytes);
        int found = -1;
        for (int offset = 16; offset <= searchEnd; offset++)
        {
            if ((offset & 0xFFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (!bytes.Slice(offset, 4).SequenceEqual(marker) ||
                !bytes.Slice(offset + 4, 4).SequenceEqual(marker))
                continue;
            if (offset < 8 || !bytes.Slice(offset - 4, 4).SequenceEqual(".CC4"u8))
                continue;
            int version = checked((int)BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8, 4)));
            if (version is 4 or 5)
            {
                bool tagValid = bytes.Slice(offset + 12, 4).SequenceEqual("ROTV"u8) ||
                    (version == 5 && BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 12, 4)) == 0);
                if (!tagValid)
                    continue;
            }
            if (found >= 0)
                throw new InvalidDataException("TSH contains more than one plausible version-4/5 texture-sheet table.");
            found = offset;
        }
        if (found < 0)
            throw new InvalidDataException("Could not locate a supported TXSH texture-sheet table after the NuResourceHeader.");
        if (bytes[..found].IndexOf("HSERHSER"u8) < 0)
            throw new InvalidDataException("TSH is missing the expected paired HSER resource-header signature.");
        return found;
    }

    private static float ReadSingleBigEndian(ReadOnlySpan<byte> data, int offset)
    {
        int bits = BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset, 4));
        return BitConverter.Int32BitsToSingle(bits);
    }
}
