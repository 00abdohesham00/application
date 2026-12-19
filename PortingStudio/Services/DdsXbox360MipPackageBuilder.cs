using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record DdsXbox360MipPackageBuildResult(
    string SourcePath,
    long SourceBytes,
    string SourceSha256,
    string OutputDirectory,
    Xbox360TiledDdsMipPackageManifest Manifest);

/// <summary>
/// Builds a hash-auditable package containing independently tiled BC1/BC2/BC3/BC5
/// DDS mip levels. This is intermediate data, not a native Xbox 360 XPR/XG resource.
/// </summary>
public sealed class DdsXbox360MipPackageBuilder
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;

    public async Task<DdsXbox360MipPackageBuildResult> BuildAsync(
        string ddsPath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ddsPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string sourcePath = Path.GetFullPath(ddsPath);
        string outputPath = Path.GetFullPath(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(sourcePath, "DDS source");
        string? outputParent = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(outputParent) || !Directory.Exists(outputParent))
            throw new DirectoryNotFoundException("Create the DDS package parent directory before conversion.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "DDS package output parent");
        if (File.Exists(outputPath) || Directory.Exists(outputPath))
            throw new IOException("DDS package output already exists; choose a new directory.");

        string sourceDirectory = Path.GetDirectoryName(sourcePath)!;
        string relativeOutput = Path.GetRelativePath(sourceDirectory, outputPath);
        string relativeSource = Path.GetRelativePath(outputPath, sourcePath);
        if (!Path.IsPathRooted(relativeOutput) && relativeOutput != ".." &&
            !relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relativeOutput.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("DDS package output must be outside the source asset directory.");
        if (!Path.IsPathRooted(relativeSource) && relativeSource != ".." &&
            !relativeSource.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !relativeSource.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("DDS source cannot be inside the output package directory.");

        byte[] sourceBytes;
        string sourceHash;
        await using (var stream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            long length = stream.Length;
            if (length is <= 0 or > MaximumSourceBytes)
                throw new InvalidDataException("DDS source must be between 1 byte and 512 MiB.");
            sourceBytes = new byte[checked((int)length)];
            int total = 0;
            while (total < sourceBytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = await stream.ReadAsync(
                    sourceBytes.AsMemory(total, Math.Min(128 * 1024, sourceBytes.Length - total)),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    throw new EndOfStreamException("DDS source ended before its original length.");
                total += read;
            }
            if (stream.Length != length)
                throw new IOException("DDS source length changed while it was being read.");
            sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes));
        }

        cancellationToken.ThrowIfCancellationRequested();
        DdsTextureInspectionReport inspection = new DdsTextureInspector().Inspect(sourcePath, cancellationToken);
        if (inspection.Width <= 0 || inspection.Height <= 0 ||
            inspection.ArraySize != 1 || inspection.IsCubeMap ||
            inspection.ResourceDimension != "Texture2D" || inspection.Depth != 1)
            throw new NotSupportedException("Only a single non-cubemap 2D DDS texture is supported.");
        bool supportedTilerFormat = inspection.PixelFormat is
            "BC1/DXT1" or "BC2/DXT3" or "BC3/DXT5" or "BC5_UNORM" or
            "DXGI BC1_UNORM" or "DXGI BC1_UNORM_SRGB" or
            "DXGI BC2_UNORM" or "DXGI BC2_UNORM_SRGB" or
            "DXGI BC3_UNORM" or "DXGI BC3_UNORM_SRGB" or
            "DXGI BC5_UNORM";
        if (!supportedTilerFormat)
            throw new NotSupportedException(
                $"DDS format '{inspection.PixelFormat}' is not supported by the current BC1/BC2/BC3/BC5 Xenos tiler. Typeless, signed-normalized, DXT2/DXT4 and other variants require explicit format handling.");

        IReadOnlyList<Xbox360TiledDdsBaseLevel> mips =
            Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(sourceBytes, cancellationToken: cancellationToken);
        if (mips.Count != inspection.MipCount ||
            mips[0].Width != inspection.Width || mips[0].Height != inspection.Height ||
            !inspection.PixelFormat.Contains(mips[0].Format, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("DDS inspection and tiled mip-chain metadata do not agree.");

        await using (var confirmStream = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            string confirmedHash = Convert.ToHexString(
                await SHA256.HashDataAsync(confirmStream, cancellationToken).ConfigureAwait(false));
            if (!string.Equals(sourceHash, confirmedHash, StringComparison.Ordinal))
                throw new IOException("DDS source changed while the mip package was being prepared.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        Xbox360TiledDdsMipPackageManifest manifest =
            Xbox360TiledDdsMipPackageWriter.WriteNew(
                mips, outputPath, cancellationToken,
                Path.GetFileName(sourcePath), sourceBytes.LongLength, sourceHash);
        return new DdsXbox360MipPackageBuildResult(
            sourcePath, sourceBytes.LongLength, sourceHash, outputPath, manifest);
    }
}
