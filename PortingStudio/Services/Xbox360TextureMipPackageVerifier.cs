using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360TextureMipPackageVerificationReport(
    string ManifestPath,
    string TextureDataPath,
    bool IsValid,
    long ActualOutputBytes,
    string ActualOutputSha256,
    IReadOnlyList<string> Errors)
{
    public bool SourceVerified { get; init; }
    public bool ConversionVerified { get; init; }
    public long ActualSourceBytes { get; init; }
    public string ActualSourceSha256 { get; init; } = string.Empty;
}

/// <summary>
/// Verifies the bounded data file and explicit mip layout in an Xenos linear
/// mip package. It cannot prove that caller-supplied game-specific descriptors
/// are correct or that the data is accepted by Xbox 360 hardware.
/// </summary>
public sealed class Xbox360TextureMipPackageVerifier
{
    private const long MaximumManifestBytes = 4L * 1024 * 1024;
    private const long MaximumDataBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public Xbox360TextureMipPackageVerificationReport Verify(
        string manifestPath,
        CancellationToken cancellationToken = default) =>
        VerifyPackage(manifestPath, cancellationToken).Report;

    private (Xbox360TextureMipPackageVerificationReport Report,
        Xbox360TextureMipPackageManifest Manifest) VerifyPackage(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        cancellationToken.ThrowIfCancellationRequested();
        string manifestFullPath = Path.GetFullPath(manifestPath);
        if (!File.Exists(manifestFullPath))
            throw new FileNotFoundException("Xenos mip package manifest was not found.", manifestFullPath);
        FileSystemPathSafety.RejectReparsePoints(manifestFullPath, "Xenos mip package manifest");

        Xbox360TextureMipPackageManifest manifest;
        using (var input = new FileStream(
            manifestFullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length <= 0 || input.Length > MaximumManifestBytes)
                throw new InvalidDataException("Xenos mip package manifest is empty or exceeds 4 MiB.");
            byte[] manifestBytes = new byte[checked((int)input.Length)];
            input.ReadExactly(manifestBytes);
            if (input.ReadByte() != -1 || input.Length != manifestBytes.LongLength)
                throw new InvalidDataException("Xenos mip package manifest changed while it was being read.");
            using (JsonDocument document = JsonDocument.Parse(manifestBytes,
                new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow,
                    AllowTrailingCommas = false }))
                RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            manifest = JsonSerializer.Deserialize<Xbox360TextureMipPackageManifest>(manifestBytes, JsonOptions)
                ?? throw new InvalidDataException("Xenos mip package manifest is empty or invalid.");
        }

        var errors = new List<string>();
        if (manifest.SchemaVersion != 1)
            errors.Add($"Unsupported mip package schema version {manifest.SchemaVersion}.");
        if (!string.Equals(manifest.OutputFileName,
                Xbox360TextureMipPackageBuilder.DataFileName, StringComparison.Ordinal))
            errors.Add("Manifest output filename is not the expected package data filename.");
        if (string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
            manifest.SourceFileName != Path.GetFileName(manifest.SourceFileName))
            errors.Add("Manifest source filename must be a non-empty basename without directory components.");
        if (manifest.CreatedUtc == default)
            errors.Add("Manifest creation timestamp is missing or invalid.");
        bool is2DConversion = string.Equals(manifest.Conversion,
            Xbox360TextureMipPackageBuilder.ConversionDescription, StringComparison.Ordinal);
        bool is3DConversion = string.Equals(manifest.Conversion,
            Xbox360TextureMipPackageBuilder.ConversionDescription3D, StringComparison.Ordinal);
        if (!is2DConversion && !is3DConversion)
            errors.Add("Manifest conversion declaration is missing or unsupported.");
        if (manifest.Limitations is null || manifest.Limitations.Count is < 1 or > 32 ||
            manifest.Limitations.Any(item => string.IsNullOrWhiteSpace(item) || item.Length > 1024))
            errors.Add("Manifest limitations are missing or exceed the supported bounds.");
        if (manifest.SourceBytes <= 0 || manifest.SourceBytes > MaximumDataBytes)
            errors.Add("Manifest source byte count is outside the supported 1-byte to 512-MiB range.");
        if (manifest.OutputBytes <= 0 || manifest.OutputBytes > MaximumDataBytes)
            errors.Add("Manifest output byte count is outside the supported 1-byte to 512-MiB range.");
        if (!IsSha256(manifest.SourceSha256) || !IsSha256(manifest.OutputSha256))
            errors.Add("Manifest source/output digest must be a 64-character hexadecimal SHA-256 value.");
        if (manifest.Levels is null || manifest.Levels.Count is 0 or > 32)
            errors.Add("Manifest must contain between 1 and 32 mip-level records.");

        long expectedOutputOffset = 0;
        var sourceRanges = new List<(long Start, long End)>();
        if (manifest.Levels is not null && manifest.Levels.Count <= 32)
        {
            for (int index = 0; index < manifest.Levels.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Xbox360TextureMipPackageLevel? level = manifest.Levels[index];
                if (level is null)
                {
                    errors.Add($"Mip level {index} is null.");
                    continue;
                }
                if (level.Level != index)
                    errors.Add($"Mip record {index} has a non-sequential level index.");
                if (level.WidthInBlocks < 1 ||
                    level.WidthInBlocks > (is3DConversion ? 2048 : 8192) ||
                    level.HeightInBlocks < 1 ||
                    level.HeightInBlocks > (is3DConversion ? 2048 : 8192) ||
                    level.DepthInBlocks < 1 ||
                    (is2DConversion && level.DepthInBlocks != 1) ||
                    (is3DConversion && level.DepthInBlocks > 1024) ||
                    level.PitchInBlocks < level.WidthInBlocks ||
                    level.PitchInBlocks > (is3DConversion ? 2048 : 8192) ||
                    level.PitchInBlocks % 32 != 0)
                    errors.Add($"Mip level {index} has invalid dimensions or pitch/depth.");
                if (level.BytesPerBlock is not (1 or 2 or 4 or 8 or 16) ||
                    !Enum.IsDefined(level.EndianMode))
                    errors.Add($"Mip level {index} has an unsupported block size or endian mode.");
                if (level.SourceOffset < 0 || level.SourceLength <= 0 ||
                    level.SourceOffset > manifest.SourceBytes - (long)level.SourceLength)
                    errors.Add($"Mip level {index} has a source range outside the declared source file.");
                else
                    sourceRanges.Add((level.SourceOffset, checked(level.SourceOffset + level.SourceLength)));

                long expectedLevelBytes;
                try { expectedLevelBytes = checked((long)level.WidthInBlocks * level.HeightInBlocks *
                    level.DepthInBlocks * level.BytesPerBlock); }
                catch (OverflowException)
                {
                    errors.Add($"Mip level {index} output dimensions overflow.");
                    continue;
                }
                if (level.OutputLength != expectedLevelBytes)
                    errors.Add($"Mip level {index} output length does not match its block dimensions.");
                if (level.OutputOffset != expectedOutputOffset || level.OutputLength <= 0)
                    errors.Add($"Mip level {index} output range is not contiguous or has an invalid length.");
                try { expectedOutputOffset = checked(expectedOutputOffset + level.OutputLength); }
                catch (OverflowException)
                {
                    errors.Add($"Mip level {index} output range overflows.");
                    break;
                }
            }
        }

        sourceRanges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        for (int index = 1; index < sourceRanges.Count; index++)
            if (sourceRanges[index].Start < sourceRanges[index - 1].End)
                errors.Add("Manifest mip source ranges overlap.");

        if (expectedOutputOffset != manifest.OutputBytes)
            errors.Add("Manifest total output byte count does not equal the sum of its mip records.");

        string directory = Path.GetDirectoryName(manifestFullPath)!;
        string dataPath = Path.Combine(directory, Xbox360TextureMipPackageBuilder.DataFileName);
        long actualBytes = 0;
        string actualHash = string.Empty;
        if (!File.Exists(dataPath))
        {
            errors.Add("Package texture data file is missing.");
        }
        else
        {
            FileSystemPathSafety.RejectReparsePoints(dataPath, "Xenos mip package data");
            using var stream = new FileStream(
                dataPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            if (stream.Length < 0 || stream.Length > MaximumDataBytes)
                errors.Add("Package texture data exceeds the 512 MiB verification limit.");
            else
            {
                actualBytes = stream.Length;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                }
                actualHash = Convert.ToHexString(hash.GetHashAndReset());
                if (stream.Length != actualBytes)
                    errors.Add("Package texture data length changed during verification.");
                if (actualBytes != manifest.OutputBytes)
                    errors.Add("Package texture data length does not match the manifest.");
                if (!string.Equals(actualHash, manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
                    errors.Add("Package texture data SHA-256 does not match the manifest.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var report = new Xbox360TextureMipPackageVerificationReport(
            manifestFullPath, dataPath, errors.Count == 0,
            actualBytes, actualHash, errors.AsReadOnly());
        return (report, manifest);
    }

    /// <summary>
    /// Verifies the package and independently checks that the original source
    /// file still matches the byte count and SHA-256 recorded at build time.
    /// This is useful when the original game asset is retained separately.
    /// </summary>
    public Xbox360TextureMipPackageVerificationReport Verify(
        string manifestPath,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();
        (Xbox360TextureMipPackageVerificationReport package,
            Xbox360TextureMipPackageManifest manifest) = VerifyPackage(manifestPath, cancellationToken);
        string sourceFullPath = Path.GetFullPath(sourcePath);
        var errors = package.Errors.ToList();
        long actualBytes = 0;
        string actualHash = string.Empty;
        bool sourceVerified = false;
        bool conversionVerified = false;

        if (!File.Exists(sourceFullPath))
        {
            errors.Add("Original source file is missing; source integrity could not be verified.");
        }
        else
        {
            FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "Original Xenos texture source");
            using var stream = new FileStream(sourceFullPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
            if (stream.Length <= 0 || stream.Length > MaximumDataBytes)
            {
                errors.Add("Original source file is empty or exceeds the 512 MiB source verification limit.");
            }
            else
            {
                actualBytes = stream.Length;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                }
                actualHash = Convert.ToHexString(hash.GetHashAndReset());
                // Compare against the exact manifest snapshot already validated with the package.
                // Do not reopen/reparse the path: a second read would create a manifest TOCTOU gap.
                bool sourceNameMatches = string.Equals(
                    Path.GetFileName(sourceFullPath), manifest.SourceFileName, StringComparison.Ordinal);
                sourceVerified = sourceNameMatches &&
                    actualBytes == manifest.SourceBytes &&
                    string.Equals(actualHash, manifest.SourceSha256, StringComparison.OrdinalIgnoreCase);
                if (!sourceNameMatches)
                    errors.Add("Original source filename does not match the package manifest.");
                if (actualBytes != manifest.SourceBytes ||
                    !string.Equals(actualHash, manifest.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    errors.Add("Original source byte count or SHA-256 does not match the package manifest.");

                if (sourceVerified && package.IsValid)
                {
                    conversionVerified = VerifyConvertedPayloadAgainstSource(
                        manifest, sourceFullPath, package.TextureDataPath, cancellationToken,
                        out string conversionIssue);
                    if (!conversionVerified)
                        errors.Add(conversionIssue);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return package with
        {
            IsValid = package.IsValid && sourceVerified && conversionVerified,
            Errors = errors.AsReadOnly(),
            SourceVerified = sourceVerified,
            ConversionVerified = conversionVerified,
            ActualSourceBytes = actualBytes,
            ActualSourceSha256 = actualHash
        };
    }

    private static bool VerifyConvertedPayloadAgainstSource(
        Xbox360TextureMipPackageManifest manifest,
        string sourcePath,
        string outputPath,
        CancellationToken cancellationToken,
        out string issue)
    {
        issue = string.Empty;
        FileSystemPathSafety.RejectReparsePoints(sourcePath, "Source-aware Xenos texture input");
        FileSystemPathSafety.RejectReparsePoints(outputPath, "Source-aware Xenos texture output");
        using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.RandomAccess);
        using var output = new FileStream(
            outputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.RandomAccess);
        if (source.Length != manifest.SourceBytes || output.Length != manifest.OutputBytes)
        {
            issue = "Source-aware texture conversion verification found a changed source or output length.";
            return false;
        }

        bool is3D = string.Equals(
            manifest.Conversion, Xbox360TextureMipPackageBuilder.ConversionDescription3D,
            StringComparison.Ordinal);
        foreach (Xbox360TextureMipPackageLevel level in manifest.Levels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.Position = level.SourceOffset;
            byte[] tiledLevel = new byte[level.SourceLength];
            source.ReadExactly(tiledLevel);

            byte[] expected = is3D
                ? Xbox360TextureSurfaceConverter3D.ConvertTiled3D(
                    tiledLevel,
                    new Xbox360Texture3DDescriptor(
                        level.WidthInBlocks, level.HeightInBlocks, level.DepthInBlocks,
                        level.PitchInBlocks, level.BytesPerBlock, level.EndianMode),
                    cancellationToken)
                : Xbox360TextureSurfaceConverter.ConvertTiled2D(
                    tiledLevel,
                    new Xbox360Texture2DDescriptor(
                        level.WidthInBlocks, level.HeightInBlocks,
                        level.PitchInBlocks, level.BytesPerBlock, level.EndianMode),
                    cancellationToken);

            if (expected.LongLength != level.OutputLength)
            {
                issue = $"Mip level {level.Level} regenerated output length differs from its manifest.";
                return false;
            }

            output.Position = level.OutputOffset;
            byte[] comparisonBuffer = new byte[Math.Min(128 * 1024, expected.Length)];
            for (int offset = 0; offset < expected.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(comparisonBuffer.Length, expected.Length - offset);
                output.ReadExactly(comparisonBuffer.AsSpan(0, count));
                if (!expected.AsSpan(offset, count).SequenceEqual(comparisonBuffer.AsSpan(0, count)))
                {
                    issue = $"Mip level {level.Level} payload differs from the conversion regenerated from its original tiled source.";
                    return false;
                }
                offset += count;
            }
        }

        string confirmedSourceHash = ComputeSha256(source, cancellationToken);
        if (!string.Equals(confirmedSourceHash, manifest.SourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            issue = "Original texture source changed during source-aware conversion verification.";
            return false;
        }
        string confirmedOutputHash = ComputeSha256(output, cancellationToken);
        if (!string.Equals(confirmedOutputHash, manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
        {
            issue = "Texture output changed during source-aware conversion verification.";
            return false;
        }
        return true;
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Xenos mip package manifest contains duplicate property '{property.Name}' at {path}.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectDuplicateProperties(item, $"{path}[{index++}]", cancellationToken);
            }
        }
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
