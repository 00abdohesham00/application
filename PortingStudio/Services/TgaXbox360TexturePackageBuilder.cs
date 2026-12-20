using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TgaXbox360TexturePackageManifest(
    int SchemaVersion,
    DateTimeOffset CreatedUtc,
    string SourceFileName,
    long SourceBytes,
    string SourceSha256,
    string SourcePixelFormat,
    int Width,
    int Height,
    int PitchInBlocks,
    int BytesPerBlock,
    Xbox360TextureEndianMode EndianMode,
    string OutputFileName,
    long OutputBytes,
    string OutputSha256,
    string Conversion,
    IReadOnlyList<string> Limitations);

public sealed record TgaXbox360TexturePackageResult(
    string OutputDirectory,
    string TextureDataPath,
    string ManifestPath,
    TgaXbox360TexturePackageManifest Manifest);

public sealed record TgaXbox360TextureVerificationReport(
    bool IsValid,
    bool SourceVerified,
    bool ConversionReplayed,
    long ActualOutputBytes,
    string? ActualOutputSha256,
    IReadOnlyList<string> Issues);

/// <summary>
/// Persists an explicitly configured TGA-to-Xenos RGBA8 tiled surface with a
/// hash-backed manifest. This is an intermediate surface package, not a
/// native XPR/XG resource and not a game-specific texture reconstruction.
/// </summary>
public sealed class TgaXbox360TexturePackageBuilder
{
    public const string DataFileName = "texture.xenos2d";
    public const string ManifestFileName = "texture.xenos2d.manifest.json";
    public const string ConversionDescription =
        "Decode TGA to BGRA8, reorder channels to RGBA8, apply the caller-selected Xenos endian transform, then map pixels to Xenos 2D tiled address order.";
    private const long MaximumPayloadBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public TgaXbox360TexturePackageResult Build(
        string sourceTgaPath,
        string outputDirectory,
        int pitchInBlocks,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTgaPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(sourceTgaPath);
        string output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (!File.Exists(source))
            throw new FileNotFoundException("TGA source was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "TGA source");

        string? outputParent = Path.GetDirectoryName(output);
        if (string.IsNullOrWhiteSpace(outputParent))
            throw new InvalidOperationException("Texture package output must have a parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputParent, "TGA texture package output parent");

        string sourcePrefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        if (source.Equals(output, StringComparison.OrdinalIgnoreCase) ||
            output.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Texture package output and source file paths must not overlap.");
        if (Directory.Exists(output) || File.Exists(output))
            throw new IOException("Texture package output already exists; choose a new directory.");

        TgaXbox360TiledSurfaceResult encoded = new TgaToXbox360TiledSurfaceEncoder().Encode(
            source, pitchInBlocks, endianMode, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (encoded.OutputBytes <= 0 || encoded.OutputBytes > MaximumPayloadBytes ||
            encoded.TiledData.LongLength != encoded.OutputBytes)
            throw new InvalidDataException("Encoded TGA Xenos surface is empty or exceeds the 512 MiB package limit.");

        var manifest = new TgaXbox360TexturePackageManifest(
            1, DateTimeOffset.UtcNow, Path.GetFileName(source),
            encoded.SourceBytes, encoded.SourceSha256, "RGBA8",
            encoded.Width, encoded.Height, encoded.PitchInBlocks, 4, endianMode,
            DataFileName, encoded.OutputBytes, encoded.OutputSha256,
            ConversionDescription, encoded.Limitations);

        string staging = output + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            FileSystemPathSafety.RejectReparsePoints(outputParent, "TGA texture package output parent");
            FileSystemPathSafety.RejectReparsePoints(staging, "TGA texture package staging directory");

            string dataPath = Path.Combine(staging, DataFileName);
            using (var stream = new FileStream(
                dataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.SequentialScan))
            {
                stream.Write(encoded.TiledData);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using (var manifestStream = new FileStream(
                Path.Combine(staging, ManifestFileName),
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
                manifestStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            _ = new Xbox360TextureResourceLayoutDescriptorWriter()
                .WriteTgaRgba8Surface(staging, manifest, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(output) || File.Exists(output))
                throw new IOException("Texture package destination appeared during conversion.");
            Directory.Move(staging, output);
            return new TgaXbox360TexturePackageResult(
                output, Path.Combine(output, DataFileName),
                Path.Combine(output, ManifestFileName), manifest);
        }
        catch
        {
            try { if (Directory.Exists(staging)) FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    staging, "TGA texture package staging cleanup"); }
            catch { /* preserve the original conversion failure */ }
            throw;
        }
    }
}

/// <summary>
/// Verifies a TGA Xenos surface package by validating its manifest and output
/// digest, and optionally replaying the conversion from the original TGA.
/// </summary>
public sealed class TgaXbox360TexturePackageVerifier
{
    private const int MaximumManifestBytes = 1024 * 1024;
    private const long MaximumPayloadBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public TgaXbox360TextureVerificationReport Verify(
        string manifestPath,
        string? sourceTgaPath = null,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<string>();
        bool sourceVerified = false;
        bool conversionReplayed = false;
        long actualOutputBytes = 0;
        string? actualOutputHash = null;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
            cancellationToken.ThrowIfCancellationRequested();
            string manifestFullPath = Path.GetFullPath(manifestPath);
            FileSystemPathSafety.RejectReparsePoints(manifestFullPath, "TGA Xenos texture manifest");
            using var manifestStream = new FileStream(
                manifestFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            long manifestLength = manifestStream.Length;
            if (manifestLength <= 0 || manifestLength > MaximumManifestBytes)
                throw new InvalidDataException("TGA Xenos manifest must be between 1 byte and 1 MiB.");
            byte[] manifestBytes = new byte[checked((int)manifestLength)];
            manifestStream.ReadExactly(manifestBytes);
            cancellationToken.ThrowIfCancellationRequested();
            if (manifestStream.Length != manifestBytes.LongLength)
                throw new IOException("TGA Xenos manifest length changed during verification.");

            using JsonDocument document = JsonDocument.Parse(manifestBytes);
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("TGA Xenos manifest root must be a JSON object.");

            string[] required =
            [
                "schemaVersion", "createdUtc", "sourceFileName", "sourceBytes",
                "sourceSha256", "sourcePixelFormat", "width", "height",
                "pitchInBlocks", "bytesPerBlock", "endianMode", "outputFileName",
                "outputBytes", "outputSha256", "conversion", "limitations"
            ];
            foreach (string property in required)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!document.RootElement.TryGetProperty(property, out _))
                    throw new InvalidDataException($"TGA Xenos manifest is missing required property '{property}'.");
            }

            TgaXbox360TexturePackageManifest manifest =
                JsonSerializer.Deserialize<TgaXbox360TexturePackageManifest>(
                    manifestBytes, JsonOptions) ??
                throw new InvalidDataException("TGA Xenos manifest is empty.");

            if (manifest.SchemaVersion != 1)
                issues.Add("Unsupported TGA Xenos manifest schema version.");
            if (!string.Equals(manifest.SourcePixelFormat, "RGBA8", StringComparison.Ordinal))
                issues.Add("Manifest source pixel format must be RGBA8.");
            if (!string.Equals(manifest.OutputFileName, TgaXbox360TexturePackageBuilder.DataFileName, StringComparison.Ordinal))
                issues.Add("Manifest output file name is unsupported.");
            if (!string.Equals(manifest.Conversion, TgaXbox360TexturePackageBuilder.ConversionDescription, StringComparison.Ordinal))
                issues.Add("Manifest conversion declaration is unsupported.");
            if (manifest.CreatedUtc == default)
                issues.Add("Manifest creation timestamp is missing or invalid.");
            if (string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
                manifest.SourceFileName.Length > 260 ||
                Path.GetFileName(manifest.SourceFileName) != manifest.SourceFileName ||
                manifest.SourceFileName.Contains(':') ||
                manifest.SourceFileName.Contains('/') ||
                manifest.SourceFileName.Contains('\\') ||
                manifest.SourceFileName.Any(char.IsControl))
                issues.Add("Manifest source file name is unsafe or exceeds its bounded filename limit.");
            if (manifest.SourceBytes < 18 || manifest.SourceBytes > MaximumPayloadBytes)
                issues.Add("Manifest source byte count is outside the supported range.");
            if (!IsSha256(manifest.SourceSha256) || !IsSha256(manifest.OutputSha256))
                issues.Add("Manifest source or output SHA-256 value is invalid.");
            if (manifest.Width is < 1 or > 8192 || manifest.Height is < 1 or > 8192 ||
                (long)manifest.Width * manifest.Height > 64L * 1024 * 1024)
                issues.Add("Manifest texture dimensions are outside the supported range.");
            if (manifest.PitchInBlocks < manifest.Width ||
                manifest.PitchInBlocks > 8192 || manifest.PitchInBlocks % 32 != 0)
                issues.Add("Manifest Xenos pitch is invalid.");
            if (manifest.BytesPerBlock != 4 || !Enum.IsDefined(manifest.EndianMode))
                issues.Add("Manifest RGBA8 block size or endian mode is invalid.");
            if (manifest.OutputBytes <= 0 || manifest.OutputBytes > MaximumPayloadBytes)
                issues.Add("Manifest output byte count is outside the supported range.");
            if (manifest.Limitations is null || manifest.Limitations.Count is < 3 or > 32 ||
                manifest.Limitations.Any(item => string.IsNullOrWhiteSpace(item) ||
                    item.Length > 2048 || item.Any(char.IsControl)))
                issues.Add("Manifest conversion limitations are missing or outside the supported bounds.");

            if (issues.Count > 0)
                return new TgaXbox360TextureVerificationReport(
                    false, false, false, 0, null, issues.AsReadOnly());

            string directory = Path.GetDirectoryName(manifestFullPath)!;
            if (!string.Equals(Path.GetFileName(manifestFullPath),
                TgaXbox360TexturePackageBuilder.ManifestFileName, StringComparison.Ordinal))
                issues.Add("TGA Xenos manifest must use the exact package manifest filename.");

            StringComparer packagePathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var requiredPackageFiles = new HashSet<string>(
                new[]
                {
                    TgaXbox360TexturePackageBuilder.ManifestFileName,
                    TgaXbox360TexturePackageBuilder.DataFileName,
                    Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName
                }, packagePathComparer);
            var allowedPackageFiles = new HashSet<string>(
                new[]
                {
                    TgaXbox360TexturePackageBuilder.ManifestFileName,
                    TgaXbox360TexturePackageBuilder.DataFileName,
                    Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName
                }, packagePathComparer);
            bool layoutDescriptorPresent = false;
            int packageEntryCount = 0;
            foreach (string entryPath in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++packageEntryCount > 3)
                {
                    issues.Add("TGA Xenos package contains unexpected files; more than three entries are not permitted.");
                    break;
                }
                FileSystemPathSafety.RejectReparsePoints(entryPath, "TGA Xenos package entry");
                string entryName = Path.GetFileName(entryPath);
                if (Directory.Exists(entryPath) || !allowedPackageFiles.Remove(entryName))
                {
                    issues.Add($"TGA Xenos package contains an unexpected file or directory '{entryName}'.");
                    continue;
                }

                requiredPackageFiles.Remove(entryName);
                if (packagePathComparer.Equals(entryName,
                    Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName))
                    layoutDescriptorPresent = true;
            }
            if (requiredPackageFiles.Count > 0)
                issues.Add("TGA Xenos package is missing one or more required files.");
            if (issues.Count > 0)
                return new TgaXbox360TextureVerificationReport(
                    false, false, false, 0, null, issues.AsReadOnly());

            if (layoutDescriptorPresent)
            {
                string layoutPath = Path.Combine(
                    directory, Xbox360TextureResourceLayoutDescriptorWriter.TgaLayoutFileName);
                Xbox360TextureResourceLayout layout =
                    new Xbox360TextureResourceLayoutReader().Read(layoutPath, cancellationToken);
                if (!MatchesTgaLayout(layout, manifest))
                    throw new InvalidDataException(
                        "TGA Xenos layout descriptor does not match the manifest's dimensions, format, pitch, endian mode, or payload range.");
            }

            string outputPath = Path.Combine(directory, TgaXbox360TexturePackageBuilder.DataFileName);
            FileSystemPathSafety.RejectReparsePoints(outputPath, "TGA Xenos texture output");
            using var outputStream = new FileStream(
                outputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            actualOutputBytes = outputStream.Length;
            if (actualOutputBytes != manifest.OutputBytes)
                issues.Add("TGA Xenos output length does not match the manifest.");
            else
            {
                actualOutputHash = ComputeSha256(outputStream, cancellationToken);
                if (outputStream.Length != actualOutputBytes)
                    throw new IOException("TGA Xenos output length changed while its digest was calculated.");
                if (!string.Equals(actualOutputHash, manifest.OutputSha256, StringComparison.OrdinalIgnoreCase))
                    issues.Add("TGA Xenos output SHA-256 does not match the manifest.");
            }

            if (!string.IsNullOrWhiteSpace(sourceTgaPath) && issues.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TgaXbox360TiledSurfaceResult replayed = new TgaToXbox360TiledSurfaceEncoder().Encode(
                    sourceTgaPath, manifest.PitchInBlocks, manifest.EndianMode, cancellationToken);
                if (!string.Equals(replayed.SourceSha256, manifest.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                    replayed.SourceBytes != manifest.SourceBytes ||
                    replayed.Width != manifest.Width || replayed.Height != manifest.Height)
                {
                    issues.Add("Supplied TGA source does not match the identity and dimensions recorded in the manifest.");
                }
                else
                {
                    sourceVerified = true;
                    if (replayed.OutputBytes != actualOutputBytes)
                        issues.Add("Replayed TGA Xenos output length differs from the packaged output.");
                    else
                    {
                        outputStream.Position = 0;
                        byte[] buffer = new byte[128 * 1024];
                        int offset = 0;
                        while (offset < replayed.TiledData.Length)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            int wanted = Math.Min(buffer.Length, replayed.TiledData.Length - offset);
                            int read = outputStream.Read(buffer, 0, wanted);
                            if (read == 0)
                                throw new EndOfStreamException("TGA Xenos output ended during conversion replay.");
                            if (!replayed.TiledData.AsSpan(offset, read).SequenceEqual(buffer.AsSpan(0, read)))
                            {
                                issues.Add("Replayed TGA Xenos bytes do not match the packaged output.");
                                break;
                            }
                            offset += read;
                        }
                        conversionReplayed = issues.Count == 0;
                    }
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException or
            OverflowException or JsonException)
        {
            issues.Add(ex.Message);
        }

        return new TgaXbox360TextureVerificationReport(
            issues.Count == 0, sourceVerified, conversionReplayed,
            actualOutputBytes, actualOutputHash, issues.AsReadOnly());
    }

    private static bool MatchesTgaLayout(
        Xbox360TextureResourceLayout layout,
        TgaXbox360TexturePackageManifest manifest)
    {
        if (layout.SchemaVersion != 1 ||
            layout.Dimension != Xbox360TextureResourceDimension.Texture2D ||
            layout.Width != manifest.Width || layout.Height != manifest.Height ||
            layout.Depth != 1 || layout.ArraySize != 1 ||
            layout.Format != Xbox360TextureResourceFormat.RGBA8 ||
            layout.EndianMode != manifest.EndianMode ||
            !layout.IsTiled || layout.PackedMipTail ||
            layout.MinimumMipLevel != 0 || layout.MaximumMipLevel != 0 ||
            layout.BaseDataOffset != 0 || layout.BaseDataLength != manifest.OutputBytes ||
            layout.MipDataOffset != manifest.OutputBytes || layout.MipDataLength != 0 ||
            layout.Subresources is null || layout.Subresources.Count != 1)
            return false;

        Xbox360TextureResourceSubresource subresource = layout.Subresources[0];
        return subresource.MipLevel == 0 &&
            subresource.ArraySlice == 0 &&
            subresource.DataOffset == 0 &&
            subresource.DataLength == manifest.OutputBytes &&
            subresource.WidthInBlocks == manifest.Width &&
            subresource.HeightInBlocks == manifest.Height &&
            subresource.DepthInBlocks == 1 &&
            subresource.PitchInBlocks == manifest.PitchInBlocks &&
            string.Equals(layout.PackageSha256, manifest.OutputSha256,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeSha256(Stream stream, CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long bytesRead = 0;
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
            bytesRead = checked(bytesRead + count);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (bytesRead != stream.Length)
            throw new IOException("TGA Xenos output length changed while its digest was calculated.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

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
                    throw new InvalidDataException($"TGA Xenos manifest contains duplicate JSON property '{path}.{property.Name}'.");
                RejectDuplicateProperties(property.Value, path + "." + property.Name, cancellationToken);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (JsonElement child in element.EnumerateArray())
                RejectDuplicateProperties(child, path + "[" + index++ + "]", cancellationToken);
        }
    }
}
