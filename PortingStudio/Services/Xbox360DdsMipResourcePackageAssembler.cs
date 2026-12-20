using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record Xbox360DdsMipResourcePackageAssemblyResult(
    string PackagePath,
    string LayoutPath,
    long PackageBytes,
    string PackageSha256,
    Xbox360TextureResourceLayout Layout);

/// <summary>
/// Combines the independently tiled, hash-verified mip files from the DDS
/// intermediate package into one contiguous resource-data package and emits
/// an explicit schema-v1 2D layout descriptor. This is still intermediate
/// Xenos data, not a native XPR/XG resource.
/// </summary>
public sealed class Xbox360DdsMipResourcePackageAssembler
{
    public const string PackageFileName = Xbox360TiledDdsMipPackageWriter.AssembledResourcePackageFileName;
    public const string LayoutFileName = Xbox360TiledDdsMipPackageWriter.AssembledResourceLayoutFileName;

    public Xbox360DdsMipResourcePackageAssemblyResult Assemble(
        string tiledMipPackageDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tiledMipPackageDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(tiledMipPackageDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("DDS tiled-mip package directory was not found.");
        Xbox360TiledDdsMipPackageWriter.EnsureNoReparsePoints(root, "DDS tiled-mip package");

        string packagePath = Path.Combine(root, PackageFileName);
        string layoutPath = Path.Combine(root, LayoutFileName);
        if (File.Exists(packagePath) || Directory.Exists(packagePath) ||
            File.Exists(layoutPath) || Directory.Exists(layoutPath))
            throw new IOException("An assembled Xenos resource package or layout descriptor already exists.");

        Xbox360TiledDdsMipPackageManifest manifest =
            Xbox360TiledDdsMipPackageVerifier.Verify(root, cancellationToken);
        if (manifest.TotalBytes <= 0 ||
            manifest.TotalBytes > Xbox360TextureResourceLayoutReader.MaximumPackageBytes ||
            manifest.MipCount is < 1 or > Xbox360TextureResourceLayoutReader.MaximumMipLevels)
            throw new InvalidDataException("DDS mip package exceeds schema-v1 resource limits.");

        Xbox360TextureResourceFormat format = manifest.Format switch
        {
            "BC1" => Xbox360TextureResourceFormat.BC1,
            "BC2" => Xbox360TextureResourceFormat.BC2,
            "BC3" => Xbox360TextureResourceFormat.BC3,
            "BC5" => Xbox360TextureResourceFormat.BC5,
            _ => throw new NotSupportedException(
                $"DDS Xenos format '{manifest.Format}' cannot be represented by schema-v1.")
        };

        if (!Enum.TryParse(
                manifest.Mips[0].EndianMode, ignoreCase: false,
                out Xbox360TextureEndianMode endianMode) ||
            !Enum.IsDefined(endianMode) ||
            manifest.Mips.Any(mip => !string.Equals(
                mip.EndianMode, endianMode.ToString(), StringComparison.Ordinal)))
            throw new InvalidDataException("DDS mip package endian mode is invalid or inconsistent.");

        long baseBytes = manifest.Mips[0].SizeBytes;
        long mipBytes = checked(manifest.TotalBytes - baseBytes);
        long offset = 0;
        var subresources = new List<Xbox360TextureResourceSubresource>(manifest.MipCount);
        foreach (Xbox360TiledDdsMipPackageEntry mip in manifest.Mips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            subresources.Add(new(
                mip.MipLevel, 0, offset, mip.SizeBytes,
                mip.WidthInBlocks, mip.HeightInBlocks, 1, mip.PitchInBlocks));
            offset = checked(offset + mip.SizeBytes);
        }
        if (offset != manifest.TotalBytes)
            throw new InvalidDataException("DDS mip payload lengths do not sum to the declared package size.");

        var layout = new Xbox360TextureResourceLayout(
            1,
            Xbox360TextureResourceDimension.Texture2D,
            manifest.Mips[0].Width,
            manifest.Mips[0].Height,
            1,
            1,
            format,
            endianMode,
            true,
            false,
            0,
            manifest.MipCount - 1,
            0,
            baseBytes,
            baseBytes,
            mipBytes,
            subresources.AsReadOnly());

        Xbox360TextureResourceLayoutValidation validation =
            new Xbox360TextureResourceLayoutReader().Validate(layout, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Assembled DDS resource layout failed schema-v1 validation: " +
                string.Join(" ", validation.Errors));

        string stagingPath = packagePath + ".staging-" + Guid.NewGuid().ToString("N");
        bool packagePublished = false;
        bool layoutPublished = false;
        try
        {
            string packageHash;
            long writtenBytes = 0;
            using (var output = new FileStream(
                stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.SequentialScan))
            using (var packageHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer = new byte[128 * 1024];
                foreach (Xbox360TiledDdsMipPackageEntry mip in manifest.Mips)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string sourcePath = Path.GetFullPath(Path.Combine(root, mip.RelativePath));
                    string relative = Path.GetRelativePath(root, sourcePath);
                    if (Path.IsPathRooted(relative) || relative == ".." ||
                        relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                        relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                        throw new InvalidDataException($"Mip {mip.MipLevel} path escapes the package directory.");
                    if (!File.Exists(sourcePath))
                        throw new FileNotFoundException($"DDS mip {mip.MipLevel} payload is missing.", sourcePath);
                    FileSystemPathSafety.RejectReparsePoints(sourcePath, $"DDS mip {mip.MipLevel} payload");

                    using var input = new FileStream(
                        sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                        128 * 1024, FileOptions.SequentialScan);
                    if (input.Length != mip.SizeBytes)
                        throw new InvalidDataException($"DDS mip {mip.MipLevel} changed after package verification.");

                    using var mipHasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    long copied = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        mipHasher.AppendData(buffer, 0, read);
                        packageHasher.AppendData(buffer, 0, read);
                        copied = checked(copied + read);
                    }
                    string mipHash = Convert.ToHexString(mipHasher.GetHashAndReset());
                    if (copied != mip.SizeBytes ||
                        !string.Equals(mipHash, mip.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(
                            $"DDS mip {mip.MipLevel} changed or failed SHA-256 verification during assembly.");
                    writtenBytes = checked(writtenBytes + copied);
                }

                output.Flush(flushToDisk: true);
                packageHash = Convert.ToHexString(packageHasher.GetHashAndReset());
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (writtenBytes != manifest.TotalBytes)
                throw new IOException("Assembled DDS resource package length differs from the source mip manifest.");
            File.Move(stagingPath, packagePath);
            packagePublished = true;

            string writtenLayoutPath = new Xbox360TextureResourceLayoutDescriptorWriter()
                .WriteDescriptor(layout, packagePath, layoutPath, cancellationToken);
            layoutPublished = true;
            Xbox360TextureResourcePackageVerificationReport finalVerification =
                new Xbox360TextureResourcePackageVerifier().Verify(
                    writtenLayoutPath, packagePath, cancellationToken);
            if (!finalVerification.IsValid ||
                !string.Equals(finalVerification.PackageSha256, packageHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException(
                    "Combined DDS resource package failed its final descriptor, length or SHA-256 verification.");

            return new(
                packagePath, writtenLayoutPath, writtenBytes, packageHash,
                finalVerification.Layout ?? throw new InvalidDataException(
                    "Verified DDS resource descriptor was not returned by the package verifier."));
        }
        catch
        {
            try { if (File.Exists(stagingPath)) File.Delete(stagingPath); }
            catch { /* preserve the original assembly failure */ }
            if (layoutPublished)
            {
                try { if (File.Exists(layoutPath)) File.Delete(layoutPath); }
                catch { /* preserve the original assembly failure */ }
            }
            if (packagePublished)
            {
                try { if (File.Exists(packagePath)) File.Delete(packagePath); }
                catch { /* preserve the original assembly failure */ }
            }
            throw;
        }
    }
}
