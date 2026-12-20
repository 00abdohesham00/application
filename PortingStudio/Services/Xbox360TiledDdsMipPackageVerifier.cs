using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

/// <summary>
/// Performs bounded structural and integrity verification of a Porting Studio
/// tiled-mip intermediate package. This does not certify Xenos hardware metadata.
/// </summary>
public static class Xbox360TiledDdsMipPackageVerifier
{
    private const long MaximumManifestBytes = 1024 * 1024;

    public static Xbox360TiledDdsMipPackageManifest Verify(
        string packageDirectory,
        CancellationToken cancellationToken = default,
        string? originalSourcePath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string root = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("Tiled mip package directory does not exist.");
        if (HasReparsePointInPath(root))
            throw new InvalidDataException("Package directory path cannot contain symbolic links or reparse points.");

        string manifestPath = Path.Combine(root, Xbox360TiledDdsMipPackageWriter.ManifestFileName);
        if (!File.Exists(manifestPath) ||
            (File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Package manifest is missing or is a reparse point.");

        var manifestInfo = new FileInfo(manifestPath);
        if (manifestInfo.Length is <= 0 or > MaximumManifestBytes)
            throw new InvalidDataException("Package manifest is empty or exceeds the 1 MiB verification limit.");

        Xbox360TiledDdsMipPackageManifest manifest;
        try
        {
            using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using JsonDocument document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                MaxDepth = 16,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            manifest = document.RootElement.Deserialize<Xbox360TiledDdsMipPackageManifest>()
                ?? throw new InvalidDataException("Package manifest contains no JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Package manifest JSON is malformed.", ex);
        }

        if (manifest.Schema != "PortingStudio.XenosTiledDdsMipPackage.v1" ||
            manifest.PackageStatus != "INTERMEDIATE_ASSET_DATA_ONLY")
            throw new InvalidDataException("Package manifest schema or package status is unsupported.");
        if (manifest.Format is not ("BC1" or "BC2" or "BC3" or "BC5"))
            throw new InvalidDataException("Package manifest declares an unsupported BC format.");
        if (manifest.CreatedUtc == default)
            throw new InvalidDataException("Package manifest creation timestamp is missing or invalid.");
        bool hasSourceIdentity = manifest.SourceFileName is not null ||
            manifest.SourceBytes.HasValue || manifest.SourceSha256 is not null;
        if (hasSourceIdentity &&
            (string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
             manifest.SourceFileName != Path.GetFileName(manifest.SourceFileName) ||
             !manifest.SourceBytes.HasValue || manifest.SourceBytes.Value <= 0 ||
             manifest.SourceSha256 is not { Length: 64 } ||
             !manifest.SourceSha256.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Package manifest source identity is incomplete or invalid.");
        if (manifest.Limitations is null || manifest.Limitations.Count is < 1 or > 32 ||
            manifest.Limitations.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 1024))
            throw new InvalidDataException("Package manifest limitations are missing or exceed the supported bounds.");
        if (manifest.Mips is null || manifest.MipCount is < 1 or > Xbox360TiledDdsMipPackageWriter.MaximumMipCount ||
            manifest.Mips.Count != manifest.MipCount)
            throw new InvalidDataException("Package manifest mip count is invalid.");

        byte[]? sourceBytesForConversion = null;
        string? sourcePathForRecheck = null;
        if (originalSourcePath is not null)
        {
            string source = Path.GetFullPath(originalSourcePath);
            if (!File.Exists(source) || HasReparsePointInPath(source))
                throw new InvalidDataException("Original DDS source is missing or traverses a reparse point.");
            if (manifest.SourceFileName is null || !manifest.SourceBytes.HasValue ||
                manifest.SourceSha256 is null)
                throw new InvalidDataException("Package manifest does not contain source identity required for source verification.");
            var sourceInfo = new FileInfo(source);
            if (!string.Equals(sourceInfo.Name, manifest.SourceFileName, StringComparison.Ordinal) ||
                sourceInfo.Length != manifest.SourceBytes.Value ||
                sourceInfo.Length is <= 0 or > Xbox360DdsBaseLevelTiler.MaximumMipChainSourceBytes ||
                sourceInfo.Length > int.MaxValue)
                throw new InvalidDataException("Original DDS source filename or byte count does not match the supported package source range.");

            byte[] sourceBytes = new byte[checked((int)sourceInfo.Length)];
            using (var sourceStream = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan))
            {
                sourceStream.ReadExactly(sourceBytes);
                if (sourceStream.ReadByte() != -1 || sourceStream.Length != sourceBytes.LongLength)
                    throw new IOException("Original DDS source changed while it was being read for conversion verification.");
            }
            string actualSourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes));
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualSourceHash),
                    Convert.FromHexString(manifest.SourceSha256)))
                throw new InvalidDataException("Original DDS source length or SHA-256 does not match the package manifest.");

            sourceBytesForConversion = sourceBytes;
            sourcePathForRecheck = source;
        }

        int expectedBytesPerBlock = manifest.Format == "BC1" ? 8 : 16;
        int baseWidth = manifest.Mips[0]?.Width ?? 0;
        int baseHeight = manifest.Mips[0]?.Height ?? 0;
        if (manifest.MipCount > MaximumMipLevels(baseWidth, baseHeight))
            throw new InvalidDataException("Manifest mip count exceeds the maximum legal chain for its base dimensions.");

        int expectedWidth = 0;
        int expectedHeight = 0;
        string? expectedEndianMode = null;
        long totalBytes = 0;

        for (int level = 0; level < manifest.Mips.Count; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TiledDdsMipPackageEntry entry = manifest.Mips[level]
                ?? throw new InvalidDataException($"Manifest mip {level} is null.");

            if (entry.MipLevel != level ||
                entry.RelativePath != $"mip-{level:D2}.bin" ||
                Path.GetFileName(entry.RelativePath) != entry.RelativePath)
                throw new InvalidDataException($"Manifest mip {level} has an invalid index or payload path.");

            if (level == 0)
            {
                expectedWidth = entry.Width;
                expectedHeight = entry.Height;
            }
            else
            {
                expectedWidth = Math.Max(1, expectedWidth / 2);
                expectedHeight = Math.Max(1, expectedHeight / 2);
            }

            if (entry.Width != expectedWidth || entry.Height != expectedHeight ||
                entry.Width is < 1 or > Xbox360DdsBaseLevelTiler.MaximumDimensionTexels ||
                entry.Height is < 1 or > Xbox360DdsBaseLevelTiler.MaximumDimensionTexels)
                throw new InvalidDataException($"Manifest mip {level} dimensions do not form a legal DDS mip chain.");

            int widthBlocks = Math.Max(1, checked((entry.Width + 3) / 4));
            int heightBlocks = Math.Max(1, checked((entry.Height + 3) / 4));
            if (level == 0)
                expectedEndianMode = entry.EndianMode;
            else if (!string.Equals(expectedEndianMode, entry.EndianMode, StringComparison.Ordinal))
                throw new InvalidDataException("All package mips must use the same endian mode.");

            if (entry.WidthInBlocks != widthBlocks ||
                entry.HeightInBlocks != heightBlocks ||
                entry.PitchInBlocks < Math.Max(widthBlocks, Xbox360TextureUntiler.StorageAlignmentBlocks) ||
                entry.PitchInBlocks > Xbox360TextureUntiler.MaximumDimensionBlocks ||
                entry.PitchInBlocks % Xbox360TextureUntiler.StorageAlignmentBlocks != 0 ||
                entry.BytesPerBlock != expectedBytesPerBlock ||
                !Enum.TryParse(entry.EndianMode, ignoreCase: false, out Xbox360TextureEndianMode endianMode) ||
                !Enum.IsDefined(typeof(Xbox360TextureEndianMode), endianMode) ||
                entry.SizeBytes is <= 0 or > Xbox360DdsBaseLevelTiler.MaximumOutputBytes ||
                entry.SizeBytes % 4096 != 0 ||
                entry.Sha256 is null || entry.Sha256.Length != 64 ||
                !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Manifest mip {level} has invalid layout, size, endian or hash metadata.");

            long highestAddressedByte = 0;
            for (int y = 0; y < heightBlocks; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int x = 0; x < widthBlocks; x++)
                {
                    int offset = Xbox360TextureUntiler.CalculateTiledBlockOffset(
                        x, y, entry.PitchInBlocks, entry.BytesPerBlock);
                    highestAddressedByte = Math.Max(
                        highestAddressedByte, (long)offset + entry.BytesPerBlock);
                }
            }
            if (highestAddressedByte > entry.SizeBytes)
                throw new InvalidDataException($"Manifest mip {level} payload size does not cover its visible tiled region.");

            string payloadPath = Path.Combine(root, entry.RelativePath);
            if (!File.Exists(payloadPath) ||
                (File.GetAttributes(payloadPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Manifest mip {level} payload is missing or is a reparse point.");

            var payloadInfo = new FileInfo(payloadPath);
            if (payloadInfo.Length != entry.SizeBytes)
                throw new InvalidDataException($"Manifest mip {level} payload length does not match its declared size.");

            (string actualHash, long actualPayloadBytes) = HashFile(payloadPath, cancellationToken);
            if (actualPayloadBytes != entry.SizeBytes ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualHash), Convert.FromHexString(entry.Sha256)))
                throw new InvalidDataException($"Manifest mip {level} payload length or SHA-256 digest does not match its payload.");

            totalBytes = checked(totalBytes + entry.SizeBytes);
            if (totalBytes > Xbox360TiledDdsMipPackageWriter.MaximumPackageBytes)
                throw new InvalidDataException("Verified mip payloads exceed the package size limit.");
        }

        if (manifest.TotalBytes != totalBytes)
            throw new InvalidDataException("Manifest aggregate byte count does not match the verified payloads.");

        // A valid manifest must describe the complete package directory, not just
        // a subset of files. Reject stale payloads, unlisted files, subdirectories,
        // and reparse points so downstream consumers see one unambiguous inventory.
        string assembledPackagePath = Path.Combine(
            root, Xbox360TiledDdsMipPackageWriter.AssembledResourcePackageFileName);
        string assembledLayoutPath = Path.Combine(
            root, Xbox360TiledDdsMipPackageWriter.AssembledResourceLayoutFileName);
        bool hasAssembledPackage = File.Exists(assembledPackagePath) || Directory.Exists(assembledPackagePath);
        bool hasAssembledLayout = File.Exists(assembledLayoutPath) || Directory.Exists(assembledLayoutPath);
        if (hasAssembledPackage != hasAssembledLayout)
            throw new InvalidDataException("DDS package contains only one file of the assembled resource/layout pair.");

        var expectedEntries = new HashSet<string>(StringComparer.Ordinal)
        {
            Xbox360TiledDdsMipPackageWriter.ManifestFileName
        };
        for (int level = 0; level < manifest.Mips.Count; level++)
            expectedEntries.Add($"mip-{level:D2}.bin");
        if (hasAssembledPackage)
        {
            expectedEntries.Add(Xbox360TiledDdsMipPackageWriter.AssembledResourcePackageFileName);
            expectedEntries.Add(Xbox360TiledDdsMipPackageWriter.AssembledResourceLayoutFileName);
        }

        int actualEntries = 0;
        foreach (string entryPath in Directory.EnumerateFileSystemEntries(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++actualEntries > Xbox360TiledDdsMipPackageWriter.MaximumMipCount + 3)
                throw new InvalidDataException("Package directory exceeds the supported file inventory.");
            FileAttributes attributes = File.GetAttributes(entryPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Package directory contains a reparse point.");
            if ((attributes & FileAttributes.Directory) != 0)
                throw new InvalidDataException("Package directory contains an unexpected subdirectory.");
            if (!expectedEntries.Remove(Path.GetFileName(entryPath)))
                throw new InvalidDataException($"Package contains an unlisted or duplicate file: {Path.GetFileName(entryPath)}");
        }
        if (expectedEntries.Count != 0)
            throw new InvalidDataException("Package directory is missing one or more manifest-declared files.");

        if (hasAssembledPackage)
        {
            Xbox360TextureResourcePackageVerificationReport assembledVerification =
                new Xbox360TextureResourcePackageVerifier().Verify(
                    assembledLayoutPath, assembledPackagePath, cancellationToken);
            if (!assembledVerification.IsValid || assembledVerification.Layout is null ||
                !MatchesAssembledResource(assembledVerification.Layout, manifest))
                throw new InvalidDataException(
                    "DDS assembled Xenos resource package or layout descriptor does not reconcile with its mip manifest: " +
                    string.Join("; ", assembledVerification.Errors.Take(16)));
            VerifyAssembledMipPayloads(
                assembledPackagePath, manifest, cancellationToken);
        }

        if (sourceBytesForConversion is not null && sourcePathForRecheck is not null)
        {
            VerifyMipPayloadsAgainstSource(root, manifest, sourceBytesForConversion, cancellationToken);
            if (HasReparsePointInPath(sourcePathForRecheck))
                throw new InvalidDataException("Original DDS source path changed during source-aware conversion verification.");
            (string confirmedSourceHash, long confirmedSourceBytes) =
                HashFile(sourcePathForRecheck, cancellationToken);
            if (confirmedSourceBytes != manifest.SourceBytes ||
                !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(confirmedSourceHash),
                    Convert.FromHexString(manifest.SourceSha256!)))
                throw new IOException("Original DDS source changed during source-to-output conversion verification.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (HasReparsePointInPath(root))
            throw new InvalidDataException("Package directory path changed during verification.");

        return manifest;
    }

    private static void VerifyMipPayloadsAgainstSource(
        string packageRoot,
        Xbox360TiledDdsMipPackageManifest manifest,
        byte[] sourceBytes,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<Xbox360TiledDdsBaseLevel> regenerated =
            Xbox360DdsBaseLevelTiler.ConvertDdsMipChain(
                sourceBytes, cancellationToken: cancellationToken);
        if (regenerated.Count != manifest.Mips.Count)
            throw new InvalidDataException("Regenerated DDS mip count differs from the package manifest.");

        for (int level = 0; level < regenerated.Count; level++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TiledDdsBaseLevel expected = regenerated[level];
            Xbox360TiledDdsMipPackageEntry recorded = manifest.Mips[level];
            if (!string.Equals(expected.Format, manifest.Format, StringComparison.Ordinal) ||
                expected.Width != recorded.Width ||
                expected.Height != recorded.Height ||
                expected.WidthInBlocks != recorded.WidthInBlocks ||
                expected.HeightInBlocks != recorded.HeightInBlocks ||
                expected.PitchInBlocks != recorded.PitchInBlocks ||
                expected.BytesPerBlock != recorded.BytesPerBlock ||
                !string.Equals(expected.EndianMode.ToString(), recorded.EndianMode, StringComparison.Ordinal) ||
                expected.Data.LongLength != recorded.SizeBytes)
                throw new InvalidDataException(
                    $"DDS mip {level} layout or converted byte count differs from the original source.");

            string payloadPath = Path.Combine(packageRoot, recorded.RelativePath);
            if (HasReparsePointInPath(payloadPath))
                throw new InvalidDataException($"DDS mip {level} payload path traverses a reparse point.");
            using var payload = new FileStream(
                payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.RandomAccess);
            if (payload.Length != expected.Data.LongLength)
                throw new InvalidDataException($"DDS mip {level} payload length changed during source-aware verification.");

            byte[] buffer = new byte[128 * 1024];
            for (int offset = 0; offset < expected.Data.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(buffer.Length, expected.Data.Length - offset);
                payload.ReadExactly(buffer.AsSpan(0, count));
                if (!expected.Data.AsSpan(offset, count).SequenceEqual(buffer.AsSpan(0, count)))
                    throw new InvalidDataException(
                        $"DDS mip {level} payload differs from the Xenos tiling regenerated from the original DDS source.");
                offset += count;
            }
        }
    }

    private static void VerifyAssembledMipPayloads(
        string packagePath,
        Xbox360TiledDdsMipPackageManifest manifest,
        CancellationToken cancellationToken)
    {
        using var package = new FileStream(
            packagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (package.Length != manifest.TotalBytes)
            throw new InvalidDataException("Assembled DDS resource length differs from its mip manifest.");

        byte[] buffer = new byte[128 * 1024];
        long expectedOffset = 0;
        for (int i = 0; i < manifest.Mips.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Xbox360TiledDdsMipPackageEntry mip = manifest.Mips[i];
            package.Position = expectedOffset;
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long remaining = mip.SizeBytes;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requested = (int)Math.Min(buffer.Length, remaining);
                int read = package.Read(buffer, 0, requested);
                if (read == 0)
                    throw new EndOfStreamException(
                        $"Assembled DDS resource ended inside mip {mip.MipLevel}.");
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }
            string assembledMipHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(assembledMipHash, mip.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Assembled DDS resource mip {mip.MipLevel} does not match the independently verified mip payload SHA-256.");
            expectedOffset = checked(expectedOffset + mip.SizeBytes);
        }
        if (expectedOffset != package.Length)
            throw new InvalidDataException("Assembled DDS resource contains bytes outside the declared mip payload ranges.");
    }

    private static bool MatchesAssembledResource(
        Xbox360TextureResourceLayout layout,
        Xbox360TiledDdsMipPackageManifest manifest)
    {
        Xbox360TextureResourceFormat expectedFormat = manifest.Format switch
        {
            "BC1" => Xbox360TextureResourceFormat.BC1,
            "BC2" => Xbox360TextureResourceFormat.BC2,
            "BC3" => Xbox360TextureResourceFormat.BC3,
            "BC5" => Xbox360TextureResourceFormat.BC5,
            _ => (Xbox360TextureResourceFormat)(-1)
        };
        if (manifest.Mips.Count == 0)
            return false;
        long baseBytes = manifest.Mips[0].SizeBytes;
        long mipBytes = manifest.TotalBytes - baseBytes;
        if (layout.Dimension != Xbox360TextureResourceDimension.Texture2D ||
            layout.Width != manifest.Mips[0].Width ||
            layout.Height != manifest.Mips[0].Height ||
            layout.Depth != 1 || layout.ArraySize != 1 ||
            layout.Format != expectedFormat ||
            !Enum.TryParse(manifest.Mips[0].EndianMode, ignoreCase: false,
                out Xbox360TextureEndianMode expectedEndian) ||
            layout.EndianMode != expectedEndian ||
            !layout.IsTiled || layout.PackedMipTail ||
            layout.MinimumMipLevel != 0 ||
            layout.MaximumMipLevel != manifest.MipCount - 1 ||
            layout.BaseDataOffset != 0 ||
            layout.BaseDataLength != baseBytes ||
            layout.MipDataOffset != baseBytes ||
            layout.MipDataLength != mipBytes ||
            layout.Subresources is null ||
            layout.Subresources.Count != manifest.Mips.Count)
            return false;

        long expectedOffset = 0;
        for (int i = 0; i < manifest.Mips.Count; i++)
        {
            Xbox360TiledDdsMipPackageEntry mip = manifest.Mips[i];
            Xbox360TextureResourceSubresource subresource = layout.Subresources[i];
            if (subresource.MipLevel != mip.MipLevel ||
                subresource.ArraySlice != 0 ||
                subresource.DataOffset != expectedOffset ||
                subresource.DataLength != mip.SizeBytes ||
                subresource.WidthInBlocks != mip.WidthInBlocks ||
                subresource.HeightInBlocks != mip.HeightInBlocks ||
                subresource.DepthInBlocks != 1 ||
                subresource.PitchInBlocks != mip.PitchInBlocks)
                return false;
            expectedOffset = checked(expectedOffset + mip.SizeBytes);
        }
        return expectedOffset == manifest.TotalBytes;
    }

    private static void RejectDuplicateProperties(
        JsonElement element,
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException(
                        $"Package manifest contains duplicate JSON property '{path}.{property.Name}'.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
        }
    }

    private static int MaximumMipLevels(int width, int height)
    {
        int levels = 1;
        int dimension = Math.Max(width, height);
        while (dimension > 1)
        {
            dimension >>= 1;
            levels++;
        }
        return levels;
    }

    private static (string Sha256, long BytesRead) HashFile(
        string path,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        long initialLength = stream.Length;
        byte[] buffer = new byte[128 * 1024];
        long bytesRead = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            bytesRead = checked(bytesRead + read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (stream.Length != initialLength || bytesRead != initialLength)
            throw new InvalidDataException("A package file changed length while its digest was being verified.");
        return (Convert.ToHexString(hash.GetHashAndReset()), bytesRead);
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;
        if (PathExists(current) && IsReparsePoint(current))
            return true;

        foreach (string segment in fullPath[root.Length..].Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (PathExists(current) && IsReparsePoint(current))
                return true;
        }
        return false;
    }

    private static bool PathExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
}
