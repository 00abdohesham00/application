using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

public sealed record Ps4SfoEntry(string Key, ushort Format, uint Length, uint MaximumLength, string Type, string Value);

public sealed record Ps4SfoReport(
    string SourcePath,
    uint Version,
    int EntryCount,
    IReadOnlyList<Ps4SfoEntry> Entries,
    IReadOnlyList<string> Warnings)
{
    public Ps4TitleMetadata Metadata => Ps4SfoMetadataInterpreter.Interpret(this);

    public string? GetValue(string key) =>
        Entries.FirstOrDefault(entry => entry.Key.Equals(key, StringComparison.Ordinal))?.Value;
}

/// <summary>
/// Bounded, read-only parser for an independently available PARAM.SFO file.
/// It does not extract encrypted PKG content or modify package data.
/// </summary>
public sealed class Ps4SfoInspector
{
    private const int HeaderSize = 20;
    private const int IndexEntrySize = 16;
    private const int MaximumFileBytes = 16 * 1024 * 1024;
    private const int MaximumEntries = 4096;
    private const int MaximumKeyBytes = 4096;
    private const int MaximumValueBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public Ps4SfoReport Inspect(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(filePath);
        if (!File.Exists(path)) throw new FileNotFoundException("PARAM.SFO file was not found.", path);
        FileSystemPathSafety.RejectReparsePoints(path, "PARAM.SFO source");

        // Read from one bounded, read-only handle so the size check and parser
        // consume the same source revision. A file that grows after a FileInfo
        // check cannot trigger an unbounded ReadAllBytes allocation.
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, FileOptions.SequentialScan);
        long sourceLength = stream.Length;
        if (sourceLength < HeaderSize || sourceLength > MaximumFileBytes)
            throw new InvalidDataException($"PARAM.SFO size must be between {HeaderSize} bytes and {MaximumFileBytes / (1024 * 1024)} MiB.");

        cancellationToken.ThrowIfCancellationRequested();
        byte[] data = new byte[checked((int)sourceLength)];
        stream.ReadExactly(data);
        cancellationToken.ThrowIfCancellationRequested();
        if (!data.AsSpan(0, 4).SequenceEqual(new byte[] { 0x00, 0x50, 0x53, 0x46 }))
            throw new InvalidDataException("PARAM.SFO magic must be 00 50 53 46 (\\0PSF).");

        uint version = U32(data, 4);
        uint keyTableOffset = U32(data, 8);
        uint dataTableOffset = U32(data, 12);
        uint count = U32(data, 16);
        if (count > MaximumEntries)
            throw new InvalidDataException($"PARAM.SFO entry count exceeds the {MaximumEntries} entry safety limit.");

        ulong indexEnd = checked((ulong)HeaderSize + (ulong)count * IndexEntrySize);
        if (indexEnd > (ulong)data.Length)
            throw new InvalidDataException("PARAM.SFO index table extends beyond the file.");
        if (keyTableOffset < indexEnd || keyTableOffset > data.Length ||
            dataTableOffset < keyTableOffset || dataTableOffset > data.Length)
            throw new InvalidDataException("PARAM.SFO key/data table offsets are outside the valid file ranges.");

        var entries = new List<Ps4SfoEntry>((int)count);
        var warnings = new List<string>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < (int)count; index++)
        {
            if ((index & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            int record = checked(HeaderSize + index * IndexEntrySize);
            ushort keyOffset = U16(data, record);
            ushort format = U16(data, record + 2);
            uint length = U32(data, record + 4);
            uint maximumLength = U32(data, record + 8);
            uint valueOffset = U32(data, record + 12);

            ulong keyStart = checked((ulong)keyTableOffset + keyOffset);
            if (keyStart >= (ulong)dataTableOffset)
                throw new InvalidDataException($"PARAM.SFO entry {index} key offset is outside the key table.");
            int keyStartIndex = checked((int)keyStart);
            // Bound the terminator search itself. Searching the entire remaining key
            // table for every entry lets malformed offsets trigger quadratic work.
            int keySearchLength = checked((int)Math.Min(
                (ulong)MaximumKeyBytes + 1,
                (ulong)dataTableOffset - keyStart));
            int keyEnd = Array.IndexOf(data, (byte)0, keyStartIndex, keySearchLength);
            if (keyEnd < 0 || keyEnd - keyStartIndex > MaximumKeyBytes)
                throw new InvalidDataException($"PARAM.SFO entry {index} has an unterminated or oversized key.");
            string key;
            try { key = StrictUtf8.GetString(data, keyStartIndex, keyEnd - keyStartIndex); }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidDataException($"PARAM.SFO entry {index} key is not valid UTF-8.", ex);
            }
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidDataException($"PARAM.SFO entry {index} has an empty key.");
            if (!seenKeys.Add(key))
                warnings.Add($"Duplicate SFO key '{key}' appears more than once; the first value is returned by GetValue.");

            if (length > maximumLength || length > MaximumValueBytes)
                throw new InvalidDataException($"PARAM.SFO value '{key}' has an invalid or oversized length.");
            ulong valueStart = checked((ulong)dataTableOffset + valueOffset);
            if (valueStart > (ulong)data.Length || length > (ulong)data.Length - valueStart)
                throw new InvalidDataException($"PARAM.SFO value '{key}' extends beyond the file.");

            ReadOnlySpan<byte> valueBytes = data.AsSpan(checked((int)valueStart), checked((int)length));
            string type;
            string value;
            switch (format)
            {
                case 0x0004:
                    type = "binary";
                    value = Convert.ToHexString(valueBytes);
                    break;
                case 0x0204:
                    type = "string";
                    if (valueBytes.IsEmpty)
                        throw new InvalidDataException($"PARAM.SFO string '{key}' has an empty payload without a terminator.");
                    if (valueBytes[^1] != 0)
                        throw new InvalidDataException($"PARAM.SFO string '{key}' is missing its terminal NUL byte.");
                    if (valueBytes[..^1].IndexOf((byte)0) >= 0)
                        throw new InvalidDataException($"PARAM.SFO string '{key}' contains an embedded NUL byte.");
                    try { value = StrictUtf8.GetString(valueBytes[..^1]); }
                    catch (DecoderFallbackException ex)
                    {
                        throw new InvalidDataException($"PARAM.SFO string '{key}' is not valid UTF-8.", ex);
                    }
                    break;
                case 0x0404:
                    type = "integer";
                    if (length != 4)
                        throw new InvalidDataException($"PARAM.SFO integer '{key}' must contain exactly four bytes.");
                    value = U32(valueBytes, 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                default:
                    type = $"unknown-0x{format:X4}";
                    value = Convert.ToHexString(valueBytes);
                    warnings.Add($"SFO key '{key}' uses unrecognized format 0x{format:X4}; raw bytes are shown.");
                    break;
            }

            entries.Add(new Ps4SfoEntry(key, format, length, maximumLength, type, value));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new Ps4SfoReport(path, version, entries.Count, entries.AsReadOnly(), warnings.AsReadOnly());
    }

    private static ushort U16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));

    private static uint U32(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));

    private static uint U32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
}
