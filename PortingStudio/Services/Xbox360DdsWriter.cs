using System.Buffers.Binary;
using System.Text;

namespace PortingStudio.Services;

/// <summary>
/// Standard DDS block-compression formats supported by the prepared Xbox 360
/// texture-output pipeline. Input mip payloads must already be linearized and
/// have any required Xenos endian transform applied.
/// </summary>
public enum Xbox360DdsFormat
{
    Bc1,
    Bc2,
    Bc3,
    Bc4,
    Bc5
}

/// <summary>
/// Writes a conventional, linear DDS file from independently untiled mip payloads.
/// This is an interchange/output container, not an Xbox 360 XPR/XG resource writer.
/// </summary>
public static class Xbox360DdsWriter
{
    public const int MaximumMipLevels = 15;
    public const long MaximumPayloadBytes = 256L * 1024 * 1024;
    private const int LegacyHeaderBytes = 128;
    private const int Dx10HeaderBytes = 20;
    private const uint DdsdCaps = 0x1;
    private const uint DdsdHeight = 0x2;
    private const uint DdsdWidth = 0x4;
    private const uint DdsdPixelFormat = 0x1000;
    private const uint DdsdMipMapCount = 0x20000;
    private const uint DdsdLinearSize = 0x80000;
    private const uint DdpfFourCc = 0x4;
    private const uint DdsCapsTexture = 0x1000;
    private const uint DdsCapsComplex = 0x8;
    private const uint DdsCapsMipMap = 0x400000;

    /// <summary>
    /// Builds a standard DDS byte array. Mip payloads must be row-major compressed
    /// blocks in top-to-bottom order, with exact dimensions for each successive mip.
    /// BC4/BC5 use a DX10 extension with a single 2D texture resource.
    /// </summary>
    public static byte[] Build(
        int width,
        int height,
        Xbox360DdsFormat format,
        IReadOnlyList<ReadOnlyMemory<byte>> mipPayloads,
        CancellationToken cancellationToken = default)
    {
        var plan = CreatePlan(width, height, format, mipPayloads, cancellationToken);
        int totalBytes = checked(plan.Header.Length + (int)plan.TotalPayloadBytes);
        byte[] output = new byte[totalBytes];
        plan.Header.CopyTo(output, 0);
        int destinationOffset = plan.Header.Length;
        foreach (ReadOnlyMemory<byte> mip in plan.Payloads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            mip.Span.CopyTo(output.AsSpan(destinationOffset, mip.Length));
            destinationOffset = checked(destinationOffset + mip.Length);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return output;
    }

    private static (byte[] Header, ReadOnlyMemory<byte>[] Payloads, long TotalPayloadBytes) CreatePlan(
        int width,
        int height,
        Xbox360DdsFormat format,
        IReadOnlyList<ReadOnlyMemory<byte>> mipPayloads,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mipPayloads);
        cancellationToken.ThrowIfCancellationRequested();
        if (width is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(height));
        if (mipPayloads.Count is < 1 or > MaximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(mipPayloads),
                $"DDS output must contain between 1 and {MaximumMipLevels} mip levels.");

        int maximumLevels = 1 + (int)Math.Floor(Math.Log2(Math.Max(width, height)));
        if (mipPayloads.Count > maximumLevels)
            throw new InvalidDataException("DDS mip count exceeds the complete chain for the supplied dimensions.");

        (int bytesPerBlock, string fourCc, uint dxgiFormat) = format switch
        {
            Xbox360DdsFormat.Bc1 => (8, "DXT1", 0u),
            Xbox360DdsFormat.Bc2 => (16, "DXT3", 0u),
            Xbox360DdsFormat.Bc3 => (16, "DXT5", 0u),
            Xbox360DdsFormat.Bc4 => (8, "DX10", 80u),
            Xbox360DdsFormat.Bc5 => (16, "DX10", 83u),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        var snapshots = new ReadOnlyMemory<byte>[mipPayloads.Count];
        long totalPayloadBytes = 0;
        int mipWidth = width;
        int mipHeight = height;
        for (int level = 0; level < snapshots.Length; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte> payload = mipPayloads[level];
            int blocksWide = Math.Max(1, checked((mipWidth + 3) / 4));
            int blocksHigh = Math.Max(1, checked((mipHeight + 3) / 4));
            long expectedBytes = checked(checked((long)blocksWide * blocksHigh) * bytesPerBlock);
            if (payload.Length != expectedBytes)
                throw new InvalidDataException(
                    $"Mip {level} payload has {payload.Length:N0} bytes; expected exactly {expectedBytes:N0} for {mipWidth}x{mipHeight} {format}.");
            totalPayloadBytes = checked(totalPayloadBytes + expectedBytes);
            if (totalPayloadBytes > MaximumPayloadBytes)
                throw new InvalidDataException(
                    $"DDS payload exceeds the {MaximumPayloadBytes:N0}-byte output limit.");
            snapshots[level] = payload;
            mipWidth = Math.Max(1, mipWidth / 2);
            mipHeight = Math.Max(1, mipHeight / 2);
        }

        int extensionBytes = dxgiFormat == 0 ? 0 : Dx10HeaderBytes;
        int headerBytes = checked(LegacyHeaderBytes + extensionBytes);
        byte[] output = new byte[headerBytes];
        "DDS "u8.CopyTo(output);
        Span<byte> header = output.AsSpan(4, 124);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], 124);
        uint flags = DdsdCaps | DdsdHeight | DdsdWidth | DdsdPixelFormat | DdsdLinearSize;
        if (snapshots.Length > 1)
            flags |= DdsdMipMapCount;
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..16], (uint)width);
        int topBlocksWide = Math.Max(1, checked((width + 3) / 4));
        int topBlocksHigh = Math.Max(1, checked((height + 3) / 4));
        uint topLevelBytes = checked((uint)checked(checked((long)topBlocksWide * topBlocksHigh) * bytesPerBlock));
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], topLevelBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], snapshots.Length > 1 ? (uint)snapshots.Length : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[72..76], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(header[76..80], DdpfFourCc);
        Encoding.ASCII.GetBytes(fourCc, header[80..84]);
        uint caps = DdsCapsTexture;
        if (snapshots.Length > 1)
            caps |= DdsCapsComplex | DdsCapsMipMap;
        BinaryPrimitives.WriteUInt32LittleEndian(header[104..108], caps);

        if (dxgiFormat != 0)
        {
            Span<byte> dx10 = output.AsSpan(LegacyHeaderBytes, Dx10HeaderBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[0..4], dxgiFormat);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[4..8], 3); // D3D10_RESOURCE_DIMENSION_TEXTURE2D
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[8..12], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[12..16], 1);
            BinaryPrimitives.WriteUInt32LittleEndian(dx10[16..20], 0);
        }

        return (output, snapshots, totalPayloadBytes);
    }

    /// <summary>
    /// Writes a DDS without replacing an existing file. A same-directory temporary
    /// file is moved into place only after the complete output has been flushed.
    /// </summary>
    public static void WriteNew(
        string outputPath,
        int width,
        int height,
        Xbox360DdsFormat format,
        IReadOnlyList<ReadOnlyMemory<byte>> mipPayloads,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = ValidateNewOutputPath(outputPath);
        string directory = Path.GetDirectoryName(fullPath)!;
        var plan = CreatePlan(width, height, format, mipPayloads, cancellationToken);
        _ = ValidateNewOutputPath(fullPath);
        string temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(plan.Header);
                foreach (ReadOnlyMemory<byte> mip in plan.Payloads)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stream.Write(mip.Span);
                }
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            _ = ValidateNewOutputPath(fullPath);
            File.Move(temporaryPath, fullPath, overwrite: false);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Preserve the original write or cancellation exception.
            }
        }
    }

    internal static string ValidateNewOutputPath(string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("The DDS output directory must already exist.");
        if (HasReparsePointInPath(fullPath))
            throw new InvalidOperationException("DDS output paths cannot pass through symbolic links or reparse points.");
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
            throw new IOException("DDS output path already exists; existing files and directories are never overwritten.");
        return fullPath;
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;
        foreach (string component in fullPath[root.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return false;
    }
}
