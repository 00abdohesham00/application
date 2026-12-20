using System.Buffers.Binary;
using System.IO.Compression;

namespace PortingStudio.Services;

/// <summary>Writes bounded 8-bit RGBA PNG files with valid zlib data and chunk CRCs.</summary>
public static class PngRgba32Writer
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly uint[] CrcTable = CreateCrcTable();
    private const int MaximumChunkPayloadBytes = 64 * 1024 * 1024;
    private const long MaximumPixels = 64L * 1024 * 1024;

    public static void Write(
        Stream destination,
        int width,
        int height,
        ReadOnlySpan<byte> rgbaPixels,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (!destination.CanWrite)
            throw new ArgumentException("PNG destination stream must be writable.", nameof(destination));
        if (width is < 1 or > 32768 || height is < 1 or > 32768 ||
            checked((long)width * height) > MaximumPixels)
            throw new InvalidDataException("PNG dimensions are outside the supported 1–32768 and 64-million-pixel limits.");
        int rowBytes = checked(width * 4);
        long expectedBytes = checked((long)rowBytes * height);
        if (rgbaPixels.Length != expectedBytes)
            throw new InvalidDataException("RGBA pixel buffer length does not match the PNG dimensions.");

        destination.Write(Signature);
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.Slice(4, 4), (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(destination, "IHDR"u8, ihdr);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                zlib.WriteByte(0); // PNG filter: None
                zlib.Write(rgbaPixels.Slice(checked(y * rowBytes), rowBytes));
            }
        }

        byte[] idat = compressed.ToArray();
        for (int offset = 0; offset < idat.Length; offset += MaximumChunkPayloadBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(MaximumChunkPayloadBytes, idat.Length - offset);
            WriteChunk(destination, "IDAT"u8, idat.AsSpan(offset, count));
        }
        WriteChunk(destination, "IEND"u8, ReadOnlySpan<byte>.Empty);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void WriteChunk(Stream destination, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)data.Length));
        destination.Write(length);
        destination.Write(type);
        destination.Write(data);

        uint crc = 0xFFFFFFFFu;
        foreach (byte value in type)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (byte value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        destination.Write(crcBytes);
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }
}
