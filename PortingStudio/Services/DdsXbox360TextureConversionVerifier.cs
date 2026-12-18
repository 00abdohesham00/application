using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record DdsXbox360TextureVerificationReport(
    bool IsValid,
    bool SourceVerified,
    bool ConversionReplayed,
    long ActualOutputBytes,
    string? ActualOutputSha256,
    IReadOnlyList<string> Issues);

/// <summary>
/// Verifies the generated DDS-to-Xenos package manifest, output payload hash,
/// and optionally replays conversion from the original DDS top mip.
/// </summary>
public sealed class DdsXbox360TextureConversionVerifier
{
    private const int MaximumManifestBytes = 1024 * 1024;
    private const long MaximumPayloadBytes = 512L * 1024 * 1024;
    private const string ExpectedOutputFileName = "texture.xenos2d";
    private const string ExpectedConversion =
        "Extract top-mip BC2/BC3 blocks from DDS, apply the explicitly selected endian transform, then map blocks to Xenos 2D tiled address order.";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    public DdsXbox360TextureVerificationReport Verify(
        string manifestPath,
        string? sourceDdsPath = null,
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
            FileSystemPathSafety.RejectReparsePoints(manifestFullPath, "Xenos texture manifest");
            using var manifestStream = new FileStream(
                manifestFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan);
            if (manifestStream.Length <= 0 || manifestStream.Length > MaximumManifestBytes)
                throw new InvalidDataException("Xenos texture manifest must be between 1 byte and 1 MiB.");
            byte[] manifestBytes = new byte[checked((int)manifestStream.Length)];
            manifestStream.ReadExactly(manifestBytes);
            cancellationToken.ThrowIfCancellationRequested();
            if (manifestStream.Length != manifestBytes.LongLength)
                throw new IOException("Xenos texture manifest length changed during verification.");

            using JsonDocument document = JsonDocument.Parse(manifestBytes);
            RejectDuplicateProperties(document.RootElement, "$", cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Xenos texture manifest root must be a JSON object.");
            string[] requiredProperties =
            [
                "schemaVersion", "createdUtc", "sourceFileName", "sourceBytes",
                "sourceSha256", "sourcePixelFormat", "width", "height",
                "widthInBlocks", "heightInBlocks", "pitchInBlocks", "bytesPerBlock",
                "endianMode", "outputFileName", "outputBytes", "outputSha256",
                "conversion", "limitations"
            ];
            foreach (string propertyName in requiredProperties)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!document.RootElement.TryGetProperty(propertyName, out _))
                    throw new InvalidDataException($"Xenos texture manifest is missing required property '{propertyName}'.");
            }
            DdsXbox360TextureConversionManifest manifest =
                JsonSerializer.Deserialize<DdsXbox360TextureConversionManifest>(
                    manifestBytes, JsonOptions) ??
                throw new InvalidDataException("Xenos texture manifest is empty.");

            if (manifest.SchemaVersion != 1)
                issues.Add("Unsupported Xenos texture manifest schema version.");
            if (!string.Equals(manifest.OutputFileName, ExpectedOutputFileName, StringComparison.Ordinal))
                issues.Add("Manifest output file name is missing or unsupported.");
            if (!string.Equals(manifest.Conversion, ExpectedConversion, StringComparison.Ordinal))
                issues.Add("Manifest conversion declaration is missing or unsupported.");
            if (string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
                Path.GetFileName(manifest.SourceFileName) != manifest.SourceFileName ||
                manifest.SourceFileName.Contains(':'))
                issues.Add("Manifest source file name is unsafe.");
            if (manifest.SourceBytes < 128 || manifest.SourceBytes > MaximumPayloadBytes)
                issues.Add("Manifest source byte count is outside the supported range.");
            if (!IsSha256(manifest.SourceSha256))
                issues.Add("Manifest source SHA-256 value is invalid.");
            if (!IsSha256(manifest.OutputSha256))
                issues.Add("Manifest output SHA-256 value is invalid.");
            if (manifest.Width is < 1 or > 32768 || manifest.Height is < 1 or > 32768 ||
                manifest.WidthInBlocks != (manifest.Width + 3) / 4 ||
                manifest.HeightInBlocks != (manifest.Height + 3) / 4)
                issues.Add("Manifest texture dimensions or block dimensions are invalid.");
            if (manifest.BytesPerBlock != 16 ||
                manifest.PitchInBlocks < manifest.WidthInBlocks ||
                manifest.PitchInBlocks > 8192 || manifest.PitchInBlocks % 32 != 0)
                issues.Add("Manifest block size or Xenos pitch is invalid.");
            if (string.IsNullOrWhiteSpace(manifest.SourcePixelFormat) ||
                (!manifest.SourcePixelFormat.Contains("BC2", StringComparison.OrdinalIgnoreCase) &&
                 !manifest.SourcePixelFormat.Contains("BC3", StringComparison.OrdinalIgnoreCase)))
                issues.Add("Manifest source format is not a supported BC2/BC3 format.");
            if (!Enum.IsDefined(manifest.EndianMode))
                issues.Add("Manifest endian mode is unsupported.");
            if (manifest.OutputBytes <= 0 || manifest.OutputBytes > MaximumPayloadBytes)
                issues.Add("Manifest output byte count is outside the supported range.");
            if (manifest.Limitations is null || manifest.Limitations.Count == 0)
                issues.Add("Manifest limitations are missing.");

            if (issues.Count > 0)
                return new DdsXbox360TextureVerificationReport(
                    false, false, false, 0, null, issues.AsReadOnly());

            string directory = Path.GetDirectoryName(manifestFullPath)!;
            string outputPath = Path.Combine(directory, ExpectedOutputFileName);
            FileSystemPathSafety.RejectReparsePoints(outputPath, "Xenos texture output");
            using var outputStream = new FileStream(
                outputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            actualOutputBytes = outputStream.Length;
            if (actualOutputBytes != manifest.OutputBytes)
                issues.Add("Xenos texture output length does not match the manifest.");
            else
            {
                actualOutputHash = Convert.ToHexString(SHA256.HashData(outputStream));
                if (!string.Equals(actualOutputHash, manifest.OutputSha256,
                    StringComparison.OrdinalIgnoreCase))
                    issues.Add("Xenos texture output SHA-256 does not match the manifest.");
            }

            if (!string.IsNullOrWhiteSpace(sourceDdsPath) && issues.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DdsBc23TopMipBlocks source = new DdsBc23TopMipBlockReader().Read(
                    sourceDdsPath, cancellationToken);
                if (!string.Equals(source.SourceSha256, manifest.SourceSha256,
                    StringComparison.OrdinalIgnoreCase) ||
                    source.SourceBytes != manifest.SourceBytes ||
                    !string.Equals(source.SourcePixelFormat, manifest.SourcePixelFormat,
                        StringComparison.Ordinal) ||
                    source.Width != manifest.Width || source.Height != manifest.Height ||
                    source.WidthInBlocks != manifest.WidthInBlocks ||
                    source.HeightInBlocks != manifest.HeightInBlocks)
                {
                    issues.Add("Supplied DDS source does not match the source identity and dimensions recorded in the manifest.");
                }
                else
                {
                    sourceVerified = true;
                    byte[] replayed = Xbox360TextureSurfaceEncoder.EncodeTiled2D(
                        source.LinearBlocks,
                        new Xbox360Texture2DDescriptor(
                            source.WidthInBlocks, source.HeightInBlocks,
                            manifest.PitchInBlocks, manifest.BytesPerBlock,
                            manifest.EndianMode),
                        cancellationToken);
                    if (replayed.LongLength != actualOutputBytes)
                    {
                        issues.Add("Replayed Xenos texture length differs from the packaged output.");
                    }
                    else
                    {
                        outputStream.Position = 0;
                        byte[] buffer = new byte[128 * 1024];
                        int offset = 0;
                        while (offset < replayed.Length)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            int wanted = Math.Min(buffer.Length, replayed.Length - offset);
                            int read = outputStream.Read(buffer, 0, wanted);
                            if (read == 0)
                                throw new EndOfStreamException("Xenos output ended during conversion replay.");
                            if (!replayed.AsSpan(offset, read).SequenceEqual(buffer.AsSpan(0, read)))
                            {
                                issues.Add("Replayed Xenos texture bytes do not match the packaged output.");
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

        return new DdsXbox360TextureVerificationReport(
            issues.Count == 0, sourceVerified, conversionReplayed,
            actualOutputBytes, actualOutputHash, issues.AsReadOnly());
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static void RejectDuplicateProperties(
        JsonElement element, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!names.Add(property.Name))
                    throw new InvalidDataException($"Xenos texture manifest contains duplicate JSON property '{path}.{property.Name}'.");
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
}
