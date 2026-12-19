using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortingStudio.Core;

namespace PortingStudio.Services;

/// <summary>
/// Writes a schema-v1 sidecar descriptor for the existing single-level TGA
/// RGBA8 tiled-surface package. The descriptor records only dimensions, pitch,
/// endian mode and verified byte ranges supplied by that package's manifest.
/// It does not infer native XPR/XG metadata or GPU allocation registers.
/// </summary>
public sealed record Xbox360TextureResourceMipPayload(
    int MipLevel,
    int Width,
    int Height,
    int PitchInBlocks,
    long DataOffset,
    long DataLength,
    string Sha256);

public sealed class Xbox360TextureResourceLayoutDescriptorWriter
{
    public const string TgaLayoutFileName = "texture.xenos2d.layout.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public string WriteTgaRgba8Surface(
        string packageDirectory,
        TgaXbox360TexturePackageManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(manifest);
        cancellationToken.ThrowIfCancellationRequested();

        string directory = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("TGA Xenos package directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(directory, "TGA Xenos package directory");

        if (manifest.SchemaVersion != 1 ||
            !string.Equals(manifest.SourcePixelFormat, "RGBA8", StringComparison.Ordinal) ||
            manifest.Width is < 1 or > 8192 ||
            manifest.Height is < 1 or > 8192 ||
            manifest.PitchInBlocks < manifest.Width ||
            manifest.PitchInBlocks > 8192 ||
            manifest.PitchInBlocks % 32 != 0 ||
            manifest.BytesPerBlock != 4 ||
            !Enum.IsDefined(manifest.EndianMode) ||
            !string.Equals(manifest.OutputFileName, TgaXbox360TexturePackageBuilder.DataFileName,
                StringComparison.Ordinal) ||
            manifest.OutputBytes <= 0 ||
            manifest.OutputBytes > Xbox360TextureResourceLayoutReader.MaximumPackageBytes ||
            !IsSha256(manifest.OutputSha256))
            throw new InvalidDataException("TGA Xenos manifest does not describe a supported schema-v1 RGBA8 surface.");

        string dataPath = Path.Combine(directory, TgaXbox360TexturePackageBuilder.DataFileName);
        if (!File.Exists(dataPath))
            throw new FileNotFoundException("TGA Xenos surface payload is missing.", dataPath);
        FileSystemPathSafety.RejectReparsePoints(dataPath, "TGA Xenos surface payload");

        string actualHash;
        using (var stream = new FileStream(
            dataPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (stream.Length != manifest.OutputBytes)
                throw new InvalidDataException("TGA Xenos payload length does not match its manifest.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            if (stream.Length != manifest.OutputBytes)
                throw new IOException("TGA Xenos payload length changed while its descriptor was being prepared.");
            actualHash = Convert.ToHexString(hash.GetHashAndReset());
        }
        if (!string.Equals(actualHash, manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("TGA Xenos payload SHA-256 does not match its manifest.");

        var layout = new Xbox360TextureResourceLayout(
            1,
            Xbox360TextureResourceDimension.Texture2D,
            manifest.Width,
            manifest.Height,
            1,
            1,
            Xbox360TextureResourceFormat.RGBA8,
            manifest.EndianMode,
            true,
            false,
            0,
            0,
            0,
            manifest.OutputBytes,
            manifest.OutputBytes,
            0,
            new[]
            {
                new Xbox360TextureResourceSubresource(
                    0, 0, 0, manifest.OutputBytes,
                    manifest.Width, manifest.Height, 1, manifest.PitchInBlocks)
            });

        Xbox360TextureResourceLayoutValidation validation =
            new Xbox360TextureResourceLayoutReader().Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Generated TGA Xenos resource descriptor failed schema validation: " +
                string.Join(" ", validation.Errors));

        string destination = Path.Combine(directory, TgaLayoutFileName);
        return WriteDescriptor(layout, dataPath, destination, cancellationToken);
    }

    public string WriteDdsBc23TopMipSurface(
        string packageDirectory,
        DdsXbox360TextureConversionManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(manifest);
        cancellationToken.ThrowIfCancellationRequested();

        string directory = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("DDS Xenos package directory was not found.");
        FileSystemPathSafety.RejectReparsePoints(directory, "DDS Xenos package directory");

        if (manifest.SchemaVersion != 1 ||
            manifest.Width is < 1 or > 8192 || manifest.Height is < 1 or > 8192 ||
            manifest.WidthInBlocks != (manifest.Width + 3) / 4 ||
            manifest.HeightInBlocks != (manifest.Height + 3) / 4 ||
            manifest.BytesPerBlock != 16 ||
            manifest.PitchInBlocks < manifest.WidthInBlocks ||
            manifest.PitchInBlocks > 8192 || manifest.PitchInBlocks % 32 != 0 ||
            !Enum.IsDefined(manifest.EndianMode) ||
            manifest.OutputBytes <= 0 ||
            manifest.OutputBytes > Xbox360TextureResourceLayoutReader.MaximumPackageBytes ||
            !IsSha256(manifest.OutputSha256))
            throw new InvalidDataException("DDS Xenos manifest does not describe a supported schema-v1 BC2/BC3 top-mip surface.");

        Xbox360TextureResourceFormat format = manifest.SourcePixelFormat is
            "BC2/DXT3" or "DXGI BC2_UNORM" or "DXGI BC2_UNORM_SRGB"
            ? Xbox360TextureResourceFormat.BC2
            : manifest.SourcePixelFormat is
                "BC3/DXT5" or "DXGI BC3_UNORM" or "DXGI BC3_UNORM_SRGB"
                ? Xbox360TextureResourceFormat.BC3
                : throw new NotSupportedException(
                    $"DDS format '{manifest.SourcePixelFormat}' cannot be represented by this BC2/BC3 layout writer.");

        string manifestPath = Path.Combine(directory, "texture.xenos2d.json");
        DdsXbox360TextureVerificationReport packageVerification =
            new DdsXbox360TextureConversionVerifier().Verify(
                manifestPath, sourceDdsPath: null, cancellationToken);
        if (!packageVerification.IsValid)
            throw new InvalidDataException(
                "DDS Xenos package must pass manifest and payload verification before descriptor creation: " +
                string.Join("; ", packageVerification.Issues));

        string dataPath = Path.Combine(directory, "texture.xenos2d");
        var layout = new Xbox360TextureResourceLayout(
            1,
            Xbox360TextureResourceDimension.Texture2D,
            manifest.Width,
            manifest.Height,
            1,
            1,
            format,
            manifest.EndianMode,
            true,
            false,
            0,
            0,
            0,
            manifest.OutputBytes,
            manifest.OutputBytes,
            0,
            new[]
            {
                new Xbox360TextureResourceSubresource(
                    0, 0, 0, manifest.OutputBytes,
                    manifest.WidthInBlocks, manifest.HeightInBlocks, 1, manifest.PitchInBlocks)
            });

        Xbox360TextureResourceLayoutValidation validation =
            new Xbox360TextureResourceLayoutReader().Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Generated DDS Xenos resource descriptor failed schema validation: " +
                string.Join(" ", validation.Errors));

        return WriteDescriptor(
            layout, dataPath,
            Path.Combine(directory, TgaLayoutFileName), cancellationToken);
    }

    /// <summary>
    /// Writes a schema-v1 resource-layout sidecar for a concatenated RGBA8 tiled
    /// texture and its explicit mip chain. The descriptor preserves verified
    /// per-mip byte ranges; it does not claim native XPR/XG layout.
    /// </summary>
    public string WriteAssetSceneRgba8Surface(
        string packagePath,
        int width,
        int height,
        Xbox360TextureEndianMode endianMode,
        long payloadBytes,
        string payloadSha256,
        IReadOnlyList<Xbox360TextureResourceMipPayload> mips,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(mips);
        cancellationToken.ThrowIfCancellationRequested();

        string package = Path.GetFullPath(packagePath);
        if (!File.Exists(package))
            throw new FileNotFoundException("AssetScene Xenos texture payload was not found.", package);
        FileSystemPathSafety.RejectReparsePoints(package, "AssetScene Xenos texture payload");
        if (width is < 1 or > 8192 || height is < 1 or > 8192 ||
            !Enum.IsDefined(endianMode) ||
            payloadBytes is <= 0 or > Xbox360TextureResourceLayoutReader.MaximumPackageBytes ||
            !IsSha256(payloadSha256) || mips.Count is < 1 or > 16)
            throw new InvalidDataException("AssetScene Xenos encoding metadata cannot be represented by the schema-v1 resource layout.");

        long expectedOffset = 0;
        var subresources = new List<Xbox360TextureResourceSubresource>(mips.Count);
        foreach (Xbox360TextureResourceMipPayload mip in mips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mip is null || mip.MipLevel != subresources.Count ||
                mip.Width != Math.Max(1, width >> mip.MipLevel) ||
                mip.Height != Math.Max(1, height >> mip.MipLevel) ||
                mip.PitchInBlocks < mip.Width || mip.PitchInBlocks > 8192 ||
                mip.PitchInBlocks % 32 != 0 || mip.DataOffset != expectedOffset ||
                mip.DataLength <= 0 || mip.DataLength < checked((long)mip.PitchInBlocks * mip.Height * 4) ||
                mip.DataOffset > payloadBytes - mip.DataLength || !IsSha256(mip.Sha256))
                throw new InvalidDataException($"AssetScene Xenos mip {subresources.Count} has invalid dimensions, pitch, range or identity.");
            subresources.Add(new(
                mip.MipLevel, 0, mip.DataOffset, mip.DataLength,
                mip.Width, mip.Height, 1, mip.PitchInBlocks));
            expectedOffset = checked(expectedOffset + mip.DataLength);
        }
        if (expectedOffset != payloadBytes)
            throw new InvalidDataException("AssetScene Xenos mip ranges do not cover the complete tiled payload.");

        var info = new FileInfo(package);
        if (info.Length != payloadBytes)
            throw new InvalidDataException("AssetScene Xenos payload length does not match the encoding result.");
        string actualHash;
        using (var stream = new FileStream(
            package, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using IncrementalHash mipHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            long bytesRead = 0;
            long mipBytesHashed = 0;
            int mipIndex = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                hash.AppendData(buffer, 0, count);

                int consumed = 0;
                while (consumed < count && mipIndex < mips.Count)
                {
                    long remaining = mips[mipIndex].DataLength - mipBytesHashed;
                    int take = checked((int)Math.Min(count - consumed, remaining));
                    mipHash.AppendData(buffer, consumed, take);
                    consumed += take;
                    mipBytesHashed = checked(mipBytesHashed + take);
                    if (mipBytesHashed == mips[mipIndex].DataLength)
                    {
                        string mipHashValue = Convert.ToHexString(mipHash.GetHashAndReset());
                        if (!string.Equals(mipHashValue, mips[mipIndex].Sha256,
                                StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(
                                $"AssetScene Xenos mip {mipIndex} SHA-256 does not match its payload range.");
                        mipIndex++;
                        mipBytesHashed = 0;
                    }
                }
                bytesRead = checked(bytesRead + count);
            }
            if (bytesRead != payloadBytes || stream.Length != payloadBytes)
                throw new IOException("AssetScene Xenos payload length changed while its descriptor was being prepared.");
            if (mipIndex != mips.Count || mipBytesHashed != 0)
                throw new InvalidDataException("AssetScene Xenos mip hashes do not cover the complete payload.");
            actualHash = Convert.ToHexString(hash.GetHashAndReset());
        }
        if (!string.Equals(actualHash, payloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AssetScene Xenos payload SHA-256 does not match the encoding result.");

        long baseLength = mips[0].DataLength;
        long mipOffset = mips.Count > 1 ? mips[1].DataOffset : payloadBytes;
        var layout = new Xbox360TextureResourceLayout(
            1, Xbox360TextureResourceDimension.Texture2D,
            width, height, 1, 1,
            Xbox360TextureResourceFormat.RGBA8, endianMode,
            true, false, 0, mips.Count - 1,
            0, baseLength, mipOffset, payloadBytes - mipOffset,
            subresources.AsReadOnly());

        return WriteDescriptor(layout, package, package + ".layout.json", cancellationToken);
    }

    /// <summary>
    /// Writes a schema-v1 descriptor for a concatenated BC1/BC2/BC3/BC5
    /// AssetScene tiled block mip chain, validating every mip hash and range.
    /// The result remains an intermediate Xenos surface package, not XPR/XG.
    /// </summary>
    public string WriteAssetSceneBlockSurface(
        string packagePath,
        AssetSceneXenosBlockTextureEncodingResult encoding,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(encoding);
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TextureResourceFormat format = encoding.Format switch
        {
            TextureFormat.Bc1 => Xbox360TextureResourceFormat.BC1,
            TextureFormat.Bc2 => Xbox360TextureResourceFormat.BC2,
            TextureFormat.Bc3 => Xbox360TextureResourceFormat.BC3,
            TextureFormat.Bc5 => Xbox360TextureResourceFormat.BC5,
            _ => throw new NotSupportedException($"AssetScene format '{encoding.Format}' is not a supported Xenos BC format.")
        };
        Xbox360TextureResourceFormatGeometry geometry =
            Xbox360TextureResourceLayoutReader.GetGeometry(format);
        string package = Path.GetFullPath(packagePath);
        if (!File.Exists(package))
            throw new FileNotFoundException("AssetScene Xenos BC payload was not found.", package);
        FileSystemPathSafety.RejectReparsePoints(package, "AssetScene Xenos BC payload");
        if (encoding.Width is < 1 or > 8192 || encoding.Height is < 1 or > 8192 ||
            encoding.BytesPerBlock != geometry.BytesPerBlock ||
            !Enum.IsDefined(encoding.EndianMode) ||
            encoding.TiledPayloadBytes is <= 0 or > Xbox360TextureResourceLayoutReader.MaximumPackageBytes ||
            !IsSha256(encoding.TiledPayloadSha256) ||
            encoding.Mips is null || encoding.Mips.Count is < 1 or > 16)
            throw new InvalidDataException("AssetScene BC encoding metadata cannot be represented by the schema-v1 resource layout.");

        long expectedOffset = 0;
        var subresources = new List<Xbox360TextureResourceSubresource>(encoding.Mips.Count);
        foreach (AssetSceneXenosBlockMipEncodingResult mip in encoding.Mips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mip is null || mip.Level != subresources.Count)
                throw new InvalidDataException($"AssetScene BC Xenos mip {subresources.Count} is missing or out of order.");
            int expectedWidthBlocks = Math.Max(1, (Math.Max(1, encoding.Width >> mip.Level) +
                geometry.BlockWidth - 1) / geometry.BlockWidth);
            int expectedHeightBlocks = Math.Max(1, (Math.Max(1, encoding.Height >> mip.Level) +
                geometry.BlockHeight - 1) / geometry.BlockHeight);
            if (mip.WidthInBlocks != expectedWidthBlocks ||
                mip.HeightInBlocks != expectedHeightBlocks ||
                mip.PitchInBlocks < mip.WidthInBlocks || mip.PitchInBlocks > 8192 ||
                mip.PitchInBlocks % 32 != 0 || mip.PayloadOffset != expectedOffset ||
                mip.PayloadBytes < checked((long)mip.PitchInBlocks * mip.HeightInBlocks * geometry.BytesPerBlock) ||
                mip.PayloadBytes <= 0 || mip.PayloadOffset > encoding.TiledPayloadBytes - mip.PayloadBytes ||
                !IsSha256(mip.PayloadSha256))
                throw new InvalidDataException($"AssetScene BC Xenos mip {subresources.Count} has invalid dimensions, pitch, range or identity.");
            subresources.Add(new(
                mip.Level, 0, mip.PayloadOffset, mip.PayloadBytes,
                mip.WidthInBlocks, mip.HeightInBlocks, 1, mip.PitchInBlocks));
            expectedOffset = checked(expectedOffset + mip.PayloadBytes);
        }
        if (expectedOffset != encoding.TiledPayloadBytes)
            throw new InvalidDataException("AssetScene BC Xenos mip ranges do not cover the complete tiled payload.");

        var info = new FileInfo(package);
        if (info.Length != encoding.TiledPayloadBytes)
            throw new InvalidDataException("AssetScene BC Xenos payload length does not match the encoding result.");
        string packageHash;
        using (var stream = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        using (IncrementalHash wholeHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (IncrementalHash mipHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            if (stream.Length != encoding.TiledPayloadBytes)
                throw new InvalidDataException("AssetScene BC Xenos payload length changed before descriptor hashing began.");
            byte[] buffer = new byte[128 * 1024];
            long bytesRead = 0;
            long mipBytesHashed = 0;
            int mipIndex = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = stream.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                if (count > encoding.TiledPayloadBytes - bytesRead)
                    throw new IOException("AssetScene BC Xenos payload grew while its descriptor was being prepared.");
                wholeHash.AppendData(buffer, 0, count);
                int consumed = 0;
                while (consumed < count && mipIndex < encoding.Mips.Count)
                {
                    long remaining = encoding.Mips[mipIndex].PayloadBytes - mipBytesHashed;
                    int take = checked((int)Math.Min(count - consumed, remaining));
                    mipHash.AppendData(buffer, consumed, take);
                    consumed += take;
                    mipBytesHashed = checked(mipBytesHashed + take);
                    if (mipBytesHashed == encoding.Mips[mipIndex].PayloadBytes)
                    {
                        string actualMipHash = Convert.ToHexString(mipHash.GetHashAndReset());
                        if (!string.Equals(actualMipHash, encoding.Mips[mipIndex].PayloadSha256,
                                StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException(
                                $"AssetScene BC Xenos mip {mipIndex} SHA-256 does not match its payload range.");
                        mipIndex++;
                        mipBytesHashed = 0;
                    }
                }
                bytesRead = checked(bytesRead + count);
            }
            if (bytesRead != encoding.TiledPayloadBytes || stream.Length != encoding.TiledPayloadBytes)
                throw new IOException("AssetScene BC Xenos payload length changed while its descriptor was being prepared.");
            if (mipIndex != encoding.Mips.Count || mipBytesHashed != 0)
                throw new InvalidDataException("AssetScene BC Xenos mip hashes do not cover the complete payload.");
            packageHash = Convert.ToHexString(wholeHash.GetHashAndReset());
        }
        if (!string.Equals(packageHash, encoding.TiledPayloadSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AssetScene BC Xenos payload SHA-256 does not match the encoding result.");

        long baseLength = encoding.Mips[0].PayloadBytes;
        long mipOffset = encoding.Mips.Count > 1 ? encoding.Mips[1].PayloadOffset : encoding.TiledPayloadBytes;
        var layout = new Xbox360TextureResourceLayout(
            1, Xbox360TextureResourceDimension.Texture2D,
            encoding.Width, encoding.Height, 1, 1, format,
            encoding.EndianMode, true, false, 0, encoding.Mips.Count - 1,
            0, baseLength, mipOffset, encoding.TiledPayloadBytes - mipOffset,
            subresources.AsReadOnly());
        return WriteDescriptor(layout, package, package + ".layout.json", cancellationToken);
    }

    public string WriteDescriptor(
        Xbox360TextureResourceLayout layout,
        string packagePath,
        string descriptorPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptorPath);
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TextureResourceLayoutValidation validation =
            new Xbox360TextureResourceLayoutReader().Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Cannot write an invalid Xenos resource descriptor: " +
                string.Join(" ", validation.Errors));

        string package = Path.GetFullPath(packagePath);
        if (!File.Exists(package))
            throw new FileNotFoundException("Xenos resource package was not found.", package);
        FileSystemPathSafety.RejectReparsePoints(package, "Xenos resource package");
        using (var input = new FileStream(
            package, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            long packageLength = input.Length;
            if (packageLength < validation.DeclaredPackageEnd ||
                packageLength > Xbox360TextureResourceLayoutReader.MaximumPackageBytes)
                throw new InvalidDataException(
                    "Xenos package length does not cover the descriptor's declared ranges or exceeds the package limit.");

            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            long bytesRead = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = input.Read(buffer, 0, buffer.Length);
                if (count == 0)
                    break;
                hash.AppendData(buffer, 0, count);
                bytesRead = checked(bytesRead + count);
            }
            if (bytesRead != packageLength || input.Length != packageLength)
                throw new IOException("Xenos package length changed while its descriptor was being written.");
            layout = layout with
            {
                PackageSha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()
            };
        }

        string destination = Path.GetFullPath(descriptorPath);
        string? parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException("Xenos descriptor destination directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(parent, "Xenos descriptor destination directory");
        if (string.Equals(package, destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Xenos descriptor and package paths must be different.");
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Xenos resource descriptor already exists.");

        string staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(
                staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, layout, JsonOptions);
                output.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, destination);
            return destination;
        }
        catch
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch { /* preserve the original descriptor failure */ }
            throw;
        }
    }

    private static bool IsSha256(string value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
