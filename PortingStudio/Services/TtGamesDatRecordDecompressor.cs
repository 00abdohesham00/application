using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace PortingStudio.Services;

public sealed record TtGamesDatRecordDecompressionReport(
    byte[] Data,
    string Compression,
    int ChunksDecoded,
    long StoredBytes,
    long UnpackedBytes,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Decodes the documented chunked TT Games record wrappers for LZ2K, raw
/// DEFLATE (DFLT) and zlib. Other codecs remain explicitly unsupported.
/// </summary>
public sealed class TtGamesDatRecordDecompressor
{
    public const int MaximumRecordBytes = 512 * 1024 * 1024;
    public const int MaximumChunks = 100_000;

    public TtGamesDatRecordDecompressionReport Decompress(
        TtGamesDatPhysicalRecord record,
        ReadOnlySpan<byte> storedBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (storedBytes.Length > MaximumRecordBytes ||
            record.UnpackedSize > MaximumRecordBytes ||
            record.StoredSize > MaximumRecordBytes)
            throw new InvalidDataException("TT Games record exceeds the 512 MiB per-record safety limit.");
        if (!record.IsWithinDatBounds)
            throw new InvalidDataException("TT Games record was not validated as within the DAT file bounds.");
        if (storedBytes.Length != record.StoredSize)
            throw new InvalidDataException("Supplied TT Games record bytes do not match the inspected stored size.");

        if (!record.IsCompressed)
        {
            if (record.UnpackedSize != storedBytes.Length)
                throw new InvalidDataException("Uncompressed TT Games record stored and unpacked sizes do not match.");
            byte[] raw = storedBytes.ToArray();
            return new(raw, "none", 0, storedBytes.Length, raw.LongLength,
                new[] { "Record was copied as raw bytes; no compression signature was decoded." });
        }

        if (record.UnpackedSize == 0)
            throw new InvalidDataException("Compressed TT Games record declares a zero-byte output.");
        using var output = new MemoryStream(checked((int)record.UnpackedSize));
        var codecs = new HashSet<string>(StringComparer.Ordinal);
        int offset = 0;
        int chunks = 0;

        while (offset < storedBytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++chunks > MaximumChunks)
                throw new InvalidDataException($"TT Games record exceeds the {MaximumChunks:N0}-chunk safety limit.");
            if (storedBytes.Length - offset < 12)
                throw new InvalidDataException("TT Games compressed record ends inside a 12-byte chunk header.");

            ReadOnlySpan<byte> header = storedBytes.Slice(offset, 12);
            string signature = Encoding.ASCII.GetString(header[..4]);
            uint chunkUnpacked;
            uint chunkCompressed;
            if (signature == "LZ2K")
            {
                chunkUnpacked = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
                chunkCompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            }
            else if (signature is "DFLT" or "ZLIB")
            {
                chunkCompressed = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
                chunkUnpacked = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
            }
            else
            {
                throw new NotSupportedException($"TT Games record compression signature '{signature}' is not supported.");
            }

            if (chunkUnpacked is 0 or > MaximumRecordBytes ||
                chunkCompressed is 0 or > MaximumRecordBytes)
                throw new InvalidDataException("TT Games compressed chunk declares an invalid input or output size.");
            int payloadOffset = checked(offset + 12);
            if (chunkCompressed > storedBytes.Length - payloadOffset)
                throw new InvalidDataException("TT Games compressed chunk payload extends beyond the stored record.");
            if (chunkUnpacked > record.UnpackedSize - output.Length)
                throw new InvalidDataException("TT Games compressed chunks exceed the record's declared unpacked size.");

            ReadOnlySpan<byte> payload = storedBytes.Slice(payloadOffset, checked((int)chunkCompressed));
            byte[] decoded;
            if (chunkCompressed == chunkUnpacked)
            {
                decoded = payload.ToArray();
            }
            else if (signature == "LZ2K")
            {
                decoded = new TtGamesLz2kDecompressor().Decompress(
                    payload, checked((int)chunkUnpacked), cancellationToken);
            }
            else
            {
                decoded = DecompressDeflate(
                    payload, checked((int)chunkUnpacked),
                    signature == "ZLIB", cancellationToken);
            }

            if (decoded.Length != chunkUnpacked)
                throw new InvalidDataException("TT Games chunk decoder returned an unexpected output length.");
            output.Write(decoded);
            codecs.Add(signature);
            offset = checked(payloadOffset + (int)chunkCompressed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (output.Length != record.UnpackedSize)
            throw new InvalidDataException(
                $"TT Games record unpacked to {output.Length:N0} bytes, expected {record.UnpackedSize:N0}.");

        string compression = codecs.Count == 1
            ? codecs.Single()
            : "mixed (" + string.Join("/", codecs.OrderBy(value => value, StringComparer.Ordinal)) + ")";
        return new(
            output.ToArray(), compression, chunks,
            storedBytes.Length, output.Length,
            Array.Empty<string>());
    }

    private static byte[] DecompressDeflate(
        ReadOnlySpan<byte> compressedBytes,
        int expectedOutputBytes,
        bool zlib,
        CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(compressedBytes.ToArray(), writable: false);
        using Stream decoder = zlib
            ? new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true)
            : new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true);
        byte[] output = new byte[expectedOutputBytes];
        int total = 0;
        while (total < output.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = decoder.Read(output, total, output.Length - total);
            if (read == 0)
                break;
            total += read;
        }
        if (total != expectedOutputBytes)
            throw new InvalidDataException(
                $"TT Games {(zlib ? "zlib" : "DFLT")} chunk produced {total:N0} bytes, expected {expectedOutputBytes:N0}.");
        if (decoder.ReadByte() != -1)
            throw new InvalidDataException("TT Games DEFLATE chunk expands beyond its declared output size.");
        return output;
    }
}
